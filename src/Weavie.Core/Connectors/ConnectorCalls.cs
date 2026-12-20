using System.Diagnostics;
using Weavie.Core.Agents;
using Weavie.Core.Configuration;
using Weavie.Core.Inference;

namespace Weavie.Core.Connectors;

/// <summary>Runs connector calls for every session on the host.</summary>
public interface IConnectorCalls {
	/// <summary>Runs one call; throws only when <paramref name="ct"/> is cancelled.</summary>
	Task<ConnectorCallOutcome> CallAsync(ConnectorCallRequest request, CancellationToken ct);

	/// <summary>The connectors the helper agent reports by <paramref name="timeLimit"/>; throws <see cref="ConnectorException"/> when it can't.</summary>
	Task<IReadOnlyList<ConnectorServer>> ListAsync(TimeSpan timeLimit, CancellationToken ct);
}

/// <summary>
/// Owns the host's one connector helper, for the agent and profile the inference settings name, read on every call.
/// A helper whose settings changed, whose process exited, that had not started when its last call gave up, or that sat
/// idle past its agent's cache lifetime is retired once its last call returns; the next call builds a new one.
/// See docs/specs/token-free-waiting/connector.md.
/// </summary>
public sealed class ConnectorCalls : IConnectorCalls, IAsyncDisposable {
	private readonly SettingsStore _settings;
	private readonly AgentProviderRegistry _providers;
	private readonly TimeProvider _time;
	private readonly Lock _gate = new();
	private Lease? _current;
	private bool _disposed;

	/// <summary>Creates the service over live settings and the provider catalog, timing idleness and deadlines with <paramref name="time"/>.</summary>
	public ConnectorCalls(SettingsStore settings, AgentProviderRegistry providers, TimeProvider time) {
		ArgumentNullException.ThrowIfNull(settings);
		ArgumentNullException.ThrowIfNull(providers);
		ArgumentNullException.ThrowIfNull(time);
		_settings = settings;
		_providers = providers;
		_time = time;
	}

	/// <summary>A service that refuses every call, for registries that never reach a helper.</summary>
	public static IConnectorCalls None { get; } = new Unavailable();

	/// <inheritdoc/>
	public async Task<ConnectorCallOutcome> CallAsync(ConnectorCallRequest request, CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(request);
		long started = _time.GetTimestamp();
		string providerId = _settings.RequireString(InferenceSettings.DefaultProvider);
		ConnectorCallOutcome outcome;
		try {
			var lease = Acquire(providerId);
			try {
				outcome = await lease.Helper.CallAsync(request, ct).ConfigureAwait(false);
			} finally {
				Release(lease);
			}
		} catch (ConnectorException ex) {
			outcome = new ConnectorCallFailure { Detail = ex.Message, Usage = null, Cold = false };
		}
		return outcome with { Provider = providerId, Elapsed = _time.GetElapsedTime(started) };
	}

	/// <inheritdoc/>
	public async Task<IReadOnlyList<ConnectorServer>> ListAsync(TimeSpan timeLimit, CancellationToken ct) {
		var lease = Acquire(_settings.RequireString(InferenceSettings.DefaultProvider));
		try {
			return await lease.Helper.ListAsync(timeLimit, ct).ConfigureAwait(false);
		} finally {
			Release(lease);
		}
	}

	private Lease Acquire(string providerId) {
		var profile = InferenceService.ReadProfile(_settings);
		if (InferenceService.Resolve(_providers, providerId, out string unavailable) is not { } provider) {
			throw new ConnectorException(unavailable);
		}
		if (provider is not IConnectorHelperProvider helpers) {
			throw new ConnectorException(
				$"inference.defaultProvider is '{providerId}', the terminal agent, which cannot fork. Set it to an ACP agent.");
		}
		ValueTask retired;
		Lease lease;
		lock (_gate) {
			ObjectDisposedException.ThrowIf(_disposed, this);
			retired = _current is { } current && (current.Provider != provider || current.Profile != profile || current.Helper.Failed)
				? RetireLocked(current)
				: ValueTask.CompletedTask;
			lease = _current ??= new Lease(helpers, profile, helpers.OpenConnectorHelper(profile, WeaviePaths.ConnectorHelperFolder(providerId), _time));
			lease.Active++;
			lease.Idle?.Dispose();
			lease.Idle = null;
		}
		_ = Observe(retired);
		return lease;
	}

	private void Release(Lease lease) {
		var retired = ValueTask.CompletedTask;
		lock (_gate) {
			if (--lease.Active > 0) return;
			if (lease != _current || lease.Helper.Failed || lease.Helper.CacheLifetime is not { } lifetime) {
				retired = RetireLocked(lease);
			} else {
				lease.Idle = _time.CreateTimer(_ => RetireIdle(lease), null, lifetime, Timeout.InfiniteTimeSpan);
			}
		}
		_ = Observe(retired);
	}

	private void RetireIdle(Lease lease) {
		var retired = ValueTask.CompletedTask;
		lock (_gate) if (lease == _current && lease.Active == 0) retired = RetireLocked(lease);
		_ = Observe(retired);
	}

	// A retired helper leaves the slot at once and is disposed once its last call returns.
	private ValueTask RetireLocked(Lease lease) {
		if (_current == lease) _current = null;
		lease.Idle?.Dispose();
		lease.Idle = null;
		return lease.Active == 0 ? lease.Helper.DisposeAsync() : ValueTask.CompletedTask;
	}

	private static async Task Observe(ValueTask disposal) {
		try {
			await disposal.ConfigureAwait(false);
		} catch (Exception ex) {
			Trace.TraceError($"A connector helper failed to stop: {ex.Message}");
		}
	}

	/// <inheritdoc/>
	public async ValueTask DisposeAsync() {
		Lease? lease;
		lock (_gate) {
			if (_disposed) return;
			_disposed = true;
			lease = _current;
			_current = null;
			lease?.Idle?.Dispose();
		}
		if (lease is not null) await lease.Helper.DisposeAsync().ConfigureAwait(false);
	}

	private sealed class Lease(IConnectorHelperProvider provider, InferenceProviderProfile profile, IConnectorHelper helper) {
		public IConnectorHelperProvider Provider => provider;
		public InferenceProviderProfile Profile => profile;
		public IConnectorHelper Helper => helper;
		public int Active { get; set; }
		public ITimer? Idle { get; set; }
	}

	private sealed class Unavailable : IConnectorCalls {
		private const string Refusal = "Connector calls are not available here.";

		public Task<ConnectorCallOutcome> CallAsync(ConnectorCallRequest request, CancellationToken ct) =>
			Task.FromResult<ConnectorCallOutcome>(new ConnectorCallFailure { Detail = Refusal, Usage = null, Cold = false });

		public Task<IReadOnlyList<ConnectorServer>> ListAsync(TimeSpan timeLimit, CancellationToken ct) => throw new ConnectorException(Refusal);
	}
}
