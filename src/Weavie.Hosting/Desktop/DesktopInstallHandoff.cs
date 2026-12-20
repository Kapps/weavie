using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Weavie.Core.Hooks;

namespace Weavie.Hosting.Desktop;

/// <summary>Passes a prepared replacement and clean-quit consent to a transient process.</summary>
internal sealed class DesktopInstallHandoff : IAsyncDisposable {
	private const string Prefix = "weavie-update-";
	private const PipeOptions PrivatePipe = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
	private readonly NamedPipeServerStream _pipe;
	private readonly Process _child;
	private readonly DesktopPreparedReplacement _prepared;
	private readonly Guid _challenge;
	private int _committed;

	private DesktopInstallHandoff(NamedPipeServerStream pipe, Process child, DesktopPreparedReplacement prepared, Guid challenge) {
		_pipe = pipe;
		_child = child;
		_prepared = prepared;
		_challenge = challenge;
	}

	internal static Task<DesktopInstallHandoff> StartAsync(DesktopPreparedReplacement prepared, CancellationToken ct) =>
		StartAsync(prepared, start => Process.Start(start) ?? throw new IOException("Unable to launch the desktop updater."), ct);

	internal static async Task<DesktopInstallHandoff> StartAsync(DesktopPreparedReplacement prepared,
		Func<ProcessStartInfo, Process> launch, CancellationToken ct) {
		string name = Prefix + Guid.NewGuid().ToString("N");
		string endpoint = PipeAddress(name);
		string helper = await prepared.StageHelperAsync(ct).ConfigureAwait(false);
		var pipe = new NamedPipeServerStream(endpoint, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PrivatePipe);
		Process? child = null;
		try {
			var start = new ProcessStartInfo(helper) {
				UseShellExecute = false,
				CreateNoWindow = true,
				WorkingDirectory = OperatingSystem.IsWindows() ? Environment.SystemDirectory : prepared.StagingRoot,
			};
			start.ArgumentList.Add(name);
			child = launch(start);
			using var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct);
			var connected = pipe.WaitForConnectionAsync(waiting.Token);
			try {
				if (await Task.WhenAny(connected, child.WaitForExitAsync(waiting.Token)).ConfigureAwait(false) != connected) {
					ct.ThrowIfCancellationRequested();
					throw new IOException("The desktop updater exited before connecting.");
				}
				await connected.ConfigureAwait(false);
			} finally {
				await waiting.CancelAsync().ConfigureAwait(false);
			}
			if (DesktopHandoffPeer.ProcessId(pipe, serverPeer: false) != child.Id) {
				throw new IOException("The desktop updater pipe connected to the wrong process.");
			}
			if (!OperatingSystem.IsWindows()) {
				// The connected socket stays open without leaving its name behind if the app crashes.
				File.Delete(endpoint);
			}

			var json = DesktopInstallHandoffJson.Default;
			await WriteAsync(pipe, prepared.Plan, json.DesktopReplacementPlan, ct).ConfigureAwait(false);
			var challenge = await ReadAsync(pipe, json.Guid, ct).ConfigureAwait(false);
			if (challenge == Guid.Empty) {
				throw new InvalidDataException("The desktop updater did not acknowledge preparation.");
			}
			return new DesktopInstallHandoff(pipe, child, prepared, challenge);
		} catch {
			pipe.Dispose();
			if (child is not null) {
				using (child) {
					await child.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
				}
			}
			throw;
		}
	}

	internal async Task CommitAsync(DesktopInstallDecision decision, CancellationToken ct) {
		ct.ThrowIfCancellationRequested();
		if (!_prepared.Matches(decision)) {
			throw new InvalidDataException("Clean quit did not approve the archive prepared for installation.");
		}
		if (Interlocked.Exchange(ref _committed, 1) != 0) {
			throw new InvalidOperationException("The desktop install handoff has already been committed.");
		}
		// Once the consent frame can reach the helper, only it may use or clean up staging.
		_prepared.RelinquishStaging();
		string? relaunchDirectory = decision.Relaunch ? Environment.CurrentDirectory : null;
		await WriteAsync(_pipe, new(_challenge, relaunchDirectory), DesktopInstallHandoffJson.Default.DesktopHandoffConsent, ct)
			.ConfigureAwait(false);
	}

	public async ValueTask DisposeAsync() {
		_pipe.Dispose();
		using (_child) {
			if (Volatile.Read(ref _committed) == 0) {
				await _child.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
			}
		}
	}

	internal static async Task<DesktopAuthorizedInstall> ReceiveAsync(string name, string helperExecutable, CancellationToken ct) {
		if (!IsPipeName(name)) {
			throw new InvalidDataException("The desktop updater requires a private handoff pipe.");
		}
		using var pipe = new NamedPipeClientStream(".", PipeAddress(name), PipeDirection.InOut, PrivatePipe);
		await pipe.ConnectAsync(0, ct).ConfigureAwait(false);
		using var parent = Process.GetProcessById(DesktopHandoffPeer.ProcessId(pipe, serverPeer: true));
		if (OperatingSystem.IsWindows()) {
			_ = parent.SafeHandle;
		}
		string parentExecutable = parent.MainModule?.FileName ?? throw new IOException("Cannot locate the quitting Weavie executable.");
		var json = DesktopInstallHandoffJson.Default;
		var plan = await ReadAsync(pipe, json.DesktopReplacementPlan, ct).ConfigureAwait(false);
		string? linuxStart = OperatingSystem.IsLinux() ? DesktopHandoffPeer.LinuxLiveProcessStart(parent.Id) : null;
		if (parent.HasExited || (OperatingSystem.IsLinux() && linuxStart is null)) {
			throw new IOException("The original Weavie process exited before confirming the handoff.");
		}

		var layout = new DesktopInstallLayout(RuntimeInformation.RuntimeIdentifier);
		var prepared = plan.Bind(parentExecutable, helperExecutable, layout);
		var challenge = Guid.NewGuid();
		await WriteAsync(pipe, challenge, json.Guid, ct).ConfigureAwait(false);
		var consent = await ReadAsync(pipe, json.DesktopHandoffConsent, ct).ConfigureAwait(false);
		if (consent.Challenge != challenge || (consent.RelaunchDirectory is { } directory && !Path.IsPathFullyQualified(directory))) {
			throw new InvalidDataException("The desktop updater received invalid clean-quit consent.");
		}

		await DesktopHandoffPeer.WaitForExitAsync(parent, linuxStart, ct).ConfigureAwait(false);
		DesktopInstallLock? lease = null;
		try {
			lease = DesktopInstallLock.EnterReplacement(prepared);
			await prepared.RevalidateAsync(ct).ConfigureAwait(false);
			return new DesktopAuthorizedInstall(prepared, lease, consent.RelaunchDirectory);
		} catch (Exception failure) {
			using (lease) {
				var state = failure is DesktopInstallationBusyException ? DesktopInstallState.Deferred : DesktopInstallState.Failed;
				try {
					new DesktopInstallJournal(prepared).Record(state, DesktopBackupLocation.None, failure.Message, first: true);
				} catch (Exception recordFailure) when (recordFailure is IOException or UnauthorizedAccessException) {
					throw new AggregateException("The desktop update stopped and its outcome could not be recorded.", failure, recordFailure);
				}
			}
			throw;
		}
	}

	private static string PipeAddress(string name) => OperatingSystem.IsWindows() ? name : Path.Combine(Path.GetTempPath(), name);

	internal static bool IsPipeName(string name) =>
		name.StartsWith(Prefix, StringComparison.Ordinal) && Guid.TryParseExact(name.AsSpan(Prefix.Length), "N", out _);

	private static Task WriteAsync<T>(PipeStream pipe, T value, JsonTypeInfo<T> type, CancellationToken ct) =>
		HookProtocol.WriteFramedAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(value, type), ct);

	private static async Task<T> ReadAsync<T>(PipeStream pipe, JsonTypeInfo<T> type, CancellationToken ct) {
		byte[] frame = await HookProtocol.ReadFramedAsync(pipe, ct).ConfigureAwait(false)
			?? throw new EndOfStreamException("The desktop updater pipe closed before the handoff was completed.");
		return JsonSerializer.Deserialize(frame, type) ?? throw new InvalidDataException("The desktop updater received an empty handoff frame.");
	}
}

/// <summary>Holds both package leases through the authorized replacement.</summary>
internal sealed record DesktopAuthorizedInstall(DesktopPreparedReplacement Prepared, DesktopInstallLock Lease, string? RelaunchDirectory) : IDisposable {
	public void Dispose() {
		Lease.Dispose();
		Prepared.Dispose();
	}
}

internal sealed record DesktopHandoffConsent(Guid Challenge, string? RelaunchDirectory);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectRequiredConstructorParameters = true,
	RespectNullableAnnotations = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false)]
[JsonSerializable(typeof(DesktopReplacementPlan))]
[JsonSerializable(typeof(DesktopHandoffConsent))]
[JsonSerializable(typeof(Guid))]
internal sealed partial class DesktopInstallHandoffJson : JsonSerializerContext;
