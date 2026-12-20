using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Weavie.Core.Diagnostics;
using Weavie.Core.Processes;

namespace Weavie.Runner;

public sealed partial class BackendManager {
	private static readonly TimeSpan HealthPollInterval = TimeSpan.FromSeconds(5);
	// Status and drain answer without the worker's message ingress, so they stay short.
	private static readonly TimeSpan ControlRequestDeadline = TimeSpan.FromSeconds(3);
	// Above the worker's own 9s ingress probe, so a busy worker answers with what it is doing instead of timing out.
	private static readonly TimeSpan HealthRequestDeadline = TimeSpan.FromSeconds(10);
	private static readonly TimeSpan StartupDeadline = TimeSpan.FromMinutes(2);

	private readonly CancellationTokenSource _healthCancellation = new();
	private readonly DiagnosticWorker _healthDiagnostics = new(message => {
		Console.WriteLine($"[health] {message}");
		Console.Out.Flush();
	});
	private readonly Task _healthMonitor;

	private async Task MonitorHealthAsync() {
		var state = new WorkerHealthMonitorState();
		try {
			while (await DelayHealthPollAsync(_healthCancellation.Token).ConfigureAwait(false)) {
				try {
					WorkspaceBackend? backend;
					lock (_gate) {
						backend = _backend;
					}

					var supervisor = backend?.Supervisor;
					if (backend is null || supervisor is null || supervisor.State != SupervisorState.Running) {
						state.Clear();
						continue;
					}

					state.Observe(backend, supervisor, DateTimeOffset.UtcNow);

					if (!state.Ready) {
						var statusProbe = await ProbeStatusAsync(backend, _healthCancellation.Token).ConfigureAwait(false);
						if (!IsCurrentGeneration(backend, supervisor, state.Generation)) {
							continue;
						}

						if (statusProbe.State == WorkerStatusProbeState.ProtocolFailure) {
							ReplaceUnhealthy(backend, state.Generation, statusProbe.Failure!);
							continue;
						}

						if (statusProbe.Status is { } status) {
							if (WorkerContractFailure(status) is { } failure) {
								ReplaceUnhealthy(backend, state.Generation, failure);
								continue;
							}

							state.MarkReady();
						}
						if (!state.Ready && DateTimeOffset.UtcNow - state.GenerationStarted >= StartupDeadline) {
							ReplaceUnhealthy(backend, state.Generation, $"worker startup did not complete within {StartupDeadline.TotalSeconds:F0} seconds");
						}

						continue;
					}
					var health = await ProbeHealthAsync(backend, _healthCancellation.Token).ConfigureAwait(false);
					switch (state.Judge(health, backend.DrainedGeneration, DateTimeOffset.UtcNow)) {
						case HealthVerdict.Healthy:
							supervisor.ReportHealthy(state.Generation);
							break;
						case HealthVerdict.Closing:
							ReportClosing(state.ClosingSince!.Value);
							break;
						case HealthVerdict.Replace:
							ReplaceUnhealthy(backend, state.Generation, health.Detail);
							break;
					}
				} catch (Exception ex) when (!_healthCancellation.IsCancellationRequested) {
					LogHealth($"monitor iteration failed: {ex}");
				}
			}
		} catch (OperationCanceledException) when (_healthCancellation.IsCancellationRequested) {
		}
	}

	internal async Task<WorkerHealth> ProbeHealthAsync(WorkspaceBackend backend, CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(backend);
		using var deadline = Deadline(HealthRequestDeadline, ct);
		try {
			using var response = await _http.GetAsync(ControlUrl(backend, "health"), deadline.Token).ConfigureAwait(false);
			string body = await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false);
			if (response.IsSuccessStatusCode) {
				return SuccessfulHealth(body);
			}

			if (response.StatusCode == HttpStatusCode.ServiceUnavailable) {
				return new WorkerHealth(WorkerHealthState.Unhealthy, HealthFailureDetail(body));
			}

			return new WorkerHealth(
				WorkerHealthState.Unhealthy,
				$"health endpoint returned HTTP {(int)response.StatusCode}");
		} catch (OperationCanceledException) when (!ct.IsCancellationRequested) {
			return new WorkerHealth(
				WorkerHealthState.Unhealthy,
				$"health endpoint did not answer within {HealthRequestDeadline.TotalSeconds:F0} seconds");
		} catch (HttpRequestException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused }) {
			return new WorkerHealth(WorkerHealthState.Unreachable, ex.Message);
		} catch (HttpRequestException ex) {
			return new WorkerHealth(WorkerHealthState.Unhealthy, ex.Message);
		}
	}

	private static async Task<bool> DelayHealthPollAsync(CancellationToken ct) {
		await Task.Delay(HealthPollInterval, ct).ConfigureAwait(false);
		return true;
	}

	private static CancellationTokenSource Deadline(TimeSpan after, CancellationToken ct) {
		var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
		deadline.CancelAfter(after);
		return deadline;
	}

	// The drain wait has no deadline, so a worker that never finishes closing shows here rather than as a quiet wait.
	private void ReportClosing(DateTimeOffset since) {
		lock (_gate) {
			if (_applyProgress is not null) {
				_applyProgress = ("updating", $"the worker is closing its sessions (since {since:HH:mm:ss} UTC)");
			}
		}
	}

	private void ReplaceUnhealthy(WorkspaceBackend backend, long generation, string reason) {
		ProcessSupervisor supervisor;
		lock (_gate) {
			if (!ReferenceEquals(_backend, backend)
				|| backend.Supervisor is not { State: SupervisorState.Running } current
				|| current.Generation != generation) {
				return;
			}

			supervisor = current;
		}

		if (supervisor.ReportUnhealthy(generation, reason)) {
			LogHealth($"replacing backend generation {generation}: {reason}");
		}
	}

	private bool IsCurrentGeneration(
		WorkspaceBackend backend,
		ProcessSupervisor supervisor,
		long generation) {
		lock (_gate) {
			return (_backend is null || ReferenceEquals(_backend, backend))
				&& ReferenceEquals(backend.Supervisor, supervisor)
				&& supervisor.State == SupervisorState.Running
				&& supervisor.Generation == generation;
		}
	}

	private void LogHealth(string message) => _healthDiagnostics.Report(message);

	private static WorkerHealth SuccessfulHealth(string body) {
		try {
			using var document = JsonDocument.Parse(body);
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object
				|| !root.TryGetProperty("healthy", out var healthy)
				|| healthy.ValueKind != JsonValueKind.True
				|| !root.TryGetProperty("activeOperations", out var active)
				|| active.ValueKind != JsonValueKind.Array) {
				return new WorkerHealth(WorkerHealthState.Unhealthy, "worker returned a malformed health payload");
			}

			if (root.TryGetProperty("lastFailure", out var failure) && failure.ValueKind == JsonValueKind.Object) {
				return new WorkerHealth(WorkerHealthState.Degraded, $"worker timed out an operation: {OperationDetail(failure)}");
			}

			// An operation with no deadline may wait on a person, so it cannot hold a worker on probation.
			var bounded = active.EnumerateArray()
				.Where(operation => operation.ValueKind != JsonValueKind.Object
					|| !operation.TryGetProperty("bounded", out var flag)
					|| flag.ValueKind != JsonValueKind.False)
				.ToArray();
			if (bounded.Length == 0) {
				return new WorkerHealth(WorkerHealthState.Healthy, "healthy");
			}

			return bounded[0].ValueKind == JsonValueKind.Object
				? new WorkerHealth(WorkerHealthState.Busy,
					$"worker has an active message operation: {OperationDetail(bounded[0])}")
				: new WorkerHealth(WorkerHealthState.Unhealthy, "worker returned a malformed health payload");
		} catch (JsonException) {
			return new WorkerHealth(WorkerHealthState.Unhealthy, "worker returned a malformed health payload");
		}
	}

	private static string HealthFailureDetail(string body) {
		try {
			using var document = JsonDocument.Parse(body);
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object) {
				return "worker reported unhealthy with a malformed health payload";
			}

			if (root.TryGetProperty("ingressResponsive", out var ingress)
				&& ingress.ValueKind == JsonValueKind.False) {
				if (root.TryGetProperty("activeOperations", out var active)
					&& active.ValueKind == JsonValueKind.Array
					&& active.GetArrayLength() > 0
					&& active[0].ValueKind == JsonValueKind.Object) {
					return $"worker message ingress is unresponsive; oldest active operation {OperationDetail(active[0])}";
				}

				return "worker message ingress is unresponsive with no active message operation";
			}

			return "worker reported unhealthy with responsive message ingress";
		} catch (JsonException) {
			return "worker reported unhealthy with a malformed health payload";
		}
	}

	private static string OperationDetail(JsonElement operation) =>
		$"{Read(operation, "id")} {Read(operation, "endpoint")} "
		+ $"{Read(operation, "feature")}.{Read(operation, "name")} "
		+ $"stuck in {Read(operation, "stage")} for {ReadNumber(operation, "elapsedMs")} ms";

	private static string Read(JsonElement element, string property) =>
		element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
			? value.GetString() ?? "?"
			: "?";

	private static long ReadNumber(JsonElement element, string property) =>
		element.TryGetProperty(property, out var value) && value.TryGetInt64(out long number) ? number : 0;
}

internal enum WorkerHealthState {
	Healthy,
	Busy,

	/// <summary>Responsive, but an operation timed out: left running, yet not good enough to confirm an update.</summary>
	Degraded,
	Unhealthy,

	/// <summary>Nothing accepted the connection: unhealthy, unless the worker is exiting after a drain.</summary>
	Unreachable,
}

internal sealed record WorkerHealth(WorkerHealthState State, string Detail);

/// <summary>What one health probe of a ready worker generation calls for.</summary>
internal enum HealthVerdict {
	Healthy,
	Wait,

	/// <summary>The generation accepted a drain and closed its listener: it is exiting, and its exit ends it.</summary>
	Closing,
	Replace,
}

internal sealed class WorkerHealthMonitorState {
	// A worker mid-request (e.g. standing up a second session's PTY + IDE-MCP server) can starve the thread
	// pool for one health-poll interval on a loaded CI runner without actually being stuck — its own message
	// operations carry a much longer (60s default) deadline and report themselves as merely "busy". Requiring
	// two consecutive misses before replacing the backend absorbs that one-off scheduling delay while still
	// catching a genuinely wedged worker on the very next poll.
	private const int UnhealthyConfirmationThreshold = 2;

	private WorkspaceBackend? _backend;
	private ProcessSupervisor? _supervisor;
	private int _unhealthyStreak;

	public long Generation { get; private set; }

	public DateTimeOffset GenerationStarted { get; private set; }

	public bool Ready { get; private set; }

	/// <summary>When this generation was first found closing after a drain.</summary>
	public DateTimeOffset? ClosingSince { get; private set; }

	public void Observe(WorkspaceBackend backend, ProcessSupervisor supervisor, DateTimeOffset now) {
		if (ReferenceEquals(_backend, backend)
			&& ReferenceEquals(_supervisor, supervisor)
			&& Generation == supervisor.Generation) {
			return;
		}

		_backend = backend;
		_supervisor = supervisor;
		Generation = supervisor.Generation;
		GenerationStarted = now;
		Ready = false;
		ClosingSince = null;
		_unhealthyStreak = 0;
	}

	public void MarkReady() => Ready = true;

	/// <summary>Judges one health probe of this generation; any answer clears the run of misses.</summary>
	public HealthVerdict Judge(WorkerHealth health, long drainedGeneration, DateTimeOffset now) {
		switch (health.State) {
			case WorkerHealthState.Unreachable when drainedGeneration == Generation:
				ClosingSince ??= now;
				return HealthVerdict.Closing;
			case WorkerHealthState.Unreachable or WorkerHealthState.Unhealthy:
				return ++_unhealthyStreak >= UnhealthyConfirmationThreshold ? HealthVerdict.Replace : HealthVerdict.Wait;
			default:
				_unhealthyStreak = 0;
				return health.State == WorkerHealthState.Busy ? HealthVerdict.Wait : HealthVerdict.Healthy;
		}
	}

	public void Clear() {
		_backend = null;
		_supervisor = null;
		Generation = 0;
		GenerationStarted = default;
		Ready = false;
		ClosingSince = null;
		_unhealthyStreak = 0;
	}
}
