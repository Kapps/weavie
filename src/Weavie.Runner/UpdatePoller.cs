using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Weavie.Core;

namespace Weavie.Runner;

/// <summary>
/// Polls the selected release channel for a newer runner bundle, stages it into the
/// <see cref="VersionStore"/> (digest-verified, spawn-contract-checked), and asks the
/// <see cref="RunnerWorkspaces"/> to drain-and-swap each worker. The runner itself keeps executing its
/// version; only a restart picks the staged one up. See docs/specs/runner-auto-update.md.
/// </summary>
public sealed class UpdatePoller : IDisposable {
	private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(15);
	private readonly UpdateChannel _channel;
	internal static readonly string AssetName = $"weavie-runner-{RuntimeInformation.RuntimeIdentifier}.tar.gz";

	private readonly VersionStore _store;
	private readonly RunnerWorkspaces _workspaces;
	private readonly HttpClient _http;
	private readonly Action<string> _log;
	private readonly CancellationTokenSource _stop = new();
	private readonly object _statusGate = new();
	// Digests this process rejected without staging, with the phase each decision keeps showing. In-memory
	// only: a corrected release is a different digest and gets a fresh decision.
	private readonly Dictionary<string, (string Phase, string? Detail)> _skipped = [];
	private string _phase = "idle";
	private string? _detail;

	/// <summary>Creates a poller over <paramref name="store"/>, updating the workers of <paramref name="workspaces"/>.</summary>
	public UpdatePoller(RunnerOptions options, VersionStore store, RunnerWorkspaces workspaces, Action<string> log)
		: this(options, store, workspaces, log, new HttpClient()) { }

	internal UpdatePoller(RunnerOptions options, VersionStore store, RunnerWorkspaces workspaces, Action<string> log, HttpClient http) {
		ArgumentNullException.ThrowIfNull(options);
		ArgumentNullException.ThrowIfNull(store);
		ArgumentNullException.ThrowIfNull(workspaces);
		ArgumentNullException.ThrowIfNull(log);
		ArgumentNullException.ThrowIfNull(http);
		_channel = options.UpdateChannel;
		_store = store;
		_workspaces = workspaces;
		_log = log;
		_http = http;
		_http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("weavie-runner", RunnerIdentity.BuildNumber));
		_http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
		if (!string.IsNullOrEmpty(options.GitHubToken)) {
			_http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.GitHubToken);
		}
	}

	/// <summary>Polls now and every 15 minutes, and confirms an unconfirmed build on the next workspace that opens with it.</summary>
	public void Start() {
		_workspaces.Opened += worker => {
			if (_store.StagedBuild is { } staged && staged != _store.ConfirmedGoodBuild) {
				_ = GuardedAsync(() => _workspaces.ConfirmStagedWorkerAsync(worker, _store, _stop.Token));
			}
		};
		_ = Task.Run(PollAsync);
	}

	private async Task PollAsync() {
		_log($"enabled — runner build {RunnerIdentity.BuildNumber}, polling {_channel.ToString().ToLowerInvariant()} every {PollInterval.TotalMinutes:0}m");
		while (!_stop.IsCancellationRequested) {
			await GuardedAsync(() => PollOnceAsync(_stop.Token)).ConfigureAwait(false);
			try {
				await Task.Delay(PollInterval, _stop.Token).ConfigureAwait(false);
			} catch (OperationCanceledException) {
				return;
			}
		}
	}

	// One guarded step of the loop: only disposal ends it. An HttpClient timeout throws
	// TaskCanceledException (an OperationCanceledException), so a slow download or hung worker must
	// surface as a failed step and retry — never silently kill updates for the life of the process.
	private async Task GuardedAsync(Func<Task> step) {
		try {
			await step().ConfigureAwait(false);
		} catch (Exception ex) when (!_stop.IsCancellationRequested
			&& ex is HttpRequestException or IOException or JsonException or InvalidDataException or OperationCanceledException) {
			SetPhase("error", ex.Message);
			_log($"update step failed: {ex.Message}");
		} catch (OperationCanceledException) {
			// disposal
		}
	}

	/// <summary>The updater's current state for the runner status page.</summary>
	public UpdateStatus Snapshot() {
		// A running apply's progress outranks the polls beside it, except a poll's error, which needs the user.
		var running = _workspaces.UpdateState;
		lock (_statusGate) {
			if (_phase == "error") {
				running = null;
			}

			return new UpdateStatus {
				Enabled = true,
				Channel = _channel.ToString().ToLowerInvariant(),
				RunnerBuild = RunnerIdentity.BuildNumber,
				Staged = _store.StagedBuild,
				Confirmed = _store.ConfirmedGoodBuild,
				Phase = running?.Phase ?? _phase,
				Detail = running is { } apply ? apply.Detail : _detail,
				RunnerBehind = RunnerIsBehind(),
			};
		}
	}

	/// <summary>The status shown when <c>--auto-update</c> is off: identity only, nothing polling.</summary>
	public static UpdateStatus Disabled() => new() {
		Enabled = false,
		RunnerBuild = RunnerIdentity.BuildNumber,
		Phase = "off",
	};

	internal async Task PollOnceAsync(CancellationToken ct) {
		using var release = await UpdateFeed.ReadAsync(_http, _channel, ct).ConfigureAwait(false);
		if (release is null) {
			SetPhase("idle", $"no {_channel.ToString().ToLowerInvariant()} release published yet");
			return;
		}

		var asset = FindAsset(release.RootElement);
		if (asset is not { } found) {
			SetPhase("error", $"{_channel.ToString().ToLowerInvariant()} has no {AssetName} asset");
			return;
		}

		lock (_statusGate) {
			// A previously rejected bundle keeps showing why instead of fading to idle.
			if (_skipped.TryGetValue(found.Digest, out var kept)) {
				(_phase, _detail) = kept;
				return;
			}
		}

		if (_store.IsKnownDigest(found.Digest)) {
			// Nothing new; only transient phases reset — a sticky rolled-back / failed outcome stays visible.
			ClearTransientPhase();
			return;
		}

		SetPhase("updating", "downloading");
		_log($"downloading update bundle ({found.Digest})");
		// Staged on the store's own volume: Stage() moves the dir into versions/, and a move out of the
		// OS temp dir (often tmpfs) would fail cross-filesystem.
		string scratch = _store.CreateStagingDir();
		try {
			string tarball = Path.Combine(scratch, AssetName);
			await DownloadAsync(found.Url, tarball, ct).ConfigureAwait(false);
			VerifyDigest(tarball, found.Digest);

			var (manifest, versionDir) = VersionStore.ExtractBundle(tarball, Path.Combine(scratch, "x"));
			switch (ClassifyCandidate(manifest, _store.StagedBuild)) {
				case UpdateCandidateDisposition.Older:
					Skip(found.Digest, "idle", $"{_channel.ToString().ToLowerInvariant()} build {manifest.BuildNumber} is older than installed build {_store.StagedBuild}; waiting for a newer release");
					return;
				case UpdateCandidateDisposition.ContractMismatch:
					Skip(found.Digest, "error",
						$"build {manifest.BuildNumber} uses spawn contract {manifest.SpawnContract}, but this runner "
							+ $"requires {RunnerIdentity.SpawnContract}; install the matching runner bundle");
					_log($"build {manifest.BuildNumber} has a different spawn contract; not staged");
					return;
				case UpdateCandidateDisposition.Current:
					_store.RecordStagedDigest(manifest.BuildNumber, found.Digest);
					SetPhase("idle", null);
					return;
			}

			await _store.StageAsync(manifest, versionDir, found.Digest, ct).ConfigureAwait(false);
			SetPhase("idle", null);
		} finally {
			try {
				Directory.Delete(scratch, recursive: true);
			} catch (IOException) {
				// Best-effort; VersionStore clears leftover staging at the next open.
			}
		}

		// Not awaited: a drain can wait days for Restart Now, and polling must go on staging newer builds meanwhile.
		_ = ApplyInBackgroundAsync(ct);
	}

	// Each workspace keeps its own outcome; any other failure ends the apply as failed, since nothing awaits it to see
	// the exception.
	private async Task ApplyInBackgroundAsync(CancellationToken ct) {
		try {
			await _workspaces.ApplyStagedUpdateAsync(_store, ct).ConfigureAwait(false);
		} catch (OperationCanceledException) when (ct.IsCancellationRequested) {
			// disposal
		} catch (Exception ex) {
			SetPhase("failed", ex.Message);
			_log($"update apply failed: {ex}");
		}
	}

	internal static UpdateCandidateDisposition ClassifyCandidate(BundleManifest manifest, int? stagedBuild) {
		if (stagedBuild is { } staged && manifest.BuildNumber < staged) {
			return UpdateCandidateDisposition.Older;
		}

		if (manifest.SpawnContract != RunnerIdentity.SpawnContract) {
			return UpdateCandidateDisposition.ContractMismatch;
		}

		return manifest.BuildNumber == stagedBuild
			? UpdateCandidateDisposition.Current
			: UpdateCandidateDisposition.Newer;
	}

	private (string Url, string Digest)? FindAsset(JsonElement release) {
		if (release.ValueKind != JsonValueKind.Object || !release.TryGetProperty("assets", out var assets)
			|| assets.ValueKind != JsonValueKind.Array) {
			return null;
		}

		foreach (var asset in assets.EnumerateArray()) {
			if (asset.ValueKind == JsonValueKind.Object && asset.TryGetProperty("name", out var name)
				&& name.ValueKind == JsonValueKind.String && name.GetString() == AssetName) {
				string? url = asset.TryGetProperty("browser_download_url", out var u) && u.ValueKind == JsonValueKind.String
					? u.GetString() : null;
				string? digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String
					? d.GetString() : null;
				if (url is null || digest is null) {
					return null;
				}

				return (url, digest);
			}
		}

		return null;
	}

	private async Task DownloadAsync(string url, string path, CancellationToken ct) {
		using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
		response.EnsureSuccessStatusCode();
		await using var file = File.Create(path);
		await response.Content.CopyToAsync(file, ct).ConfigureAwait(false);
	}

	// The release API reports each asset's digest as "sha256:<hex>"; the download must match it exactly.
	private static void VerifyDigest(string path, string expected) {
		using var stream = File.OpenRead(path);
		string actual = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
		if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)) {
			throw new InvalidDataException($"bundle digest mismatch: expected {expected}, downloaded {actual}");
		}
	}

	// Records the decision not to stage this digest, and shows its phase now and on every later poll.
	private void Skip(string digest, string phase, string? detail) {
		lock (_statusGate) {
			_skipped[digest] = (phase, detail);
			_phase = phase;
			_detail = detail;
		}
	}

	private void SetPhase(string phase, string? detail) {
		lock (_statusGate) {
			_phase = phase;
			_detail = detail;
		}
	}

	// Ends an in-flight/transient phase when a poll finds nothing new; sticky rolled-back/failed outcomes
	// stay until a genuinely new bundle supersedes them.
	private void ClearTransientPhase() {
		lock (_statusGate) {
			if (_phase is "updating" or "error") {
				_phase = "idle";
				_detail = null;
			}
		}
	}

	// Behind = the runner executes from a version dir that is no longer the staged one; a runner outside
	// any managed layout (a source build) is unmanaged, not behind.
	private bool RunnerIsBehind() =>
		ManagedRunnerLayout.RootContaining(AppContext.BaseDirectory) is not null
		&& _store.StagedBuild is { } staged
		&& RunnerIdentity.Build != staged;

	/// <inheritdoc/>
	public void Dispose() {
		_stop.Cancel();
		_http.Dispose();
	}
}

internal enum UpdateCandidateDisposition {
	Older,
	Current,
	Newer,
	ContractMismatch,
}
