using System.Globalization;
using System.Text.Json.Nodes;
using Weavie.Core.Connectors;
using Weavie.Core.Inference;
using Weavie.Core.Processes;

namespace Weavie.AgentClientProtocol;

/// <summary>
/// The warm helper agent behind connector calls: one supervised process in an empty folder and its base session.
/// A tool's first call runs in the base, alone, so the agent finds the tool there; later calls fork the base, run in
/// parallel, and close their fork. Every wait a call or listing makes ends at its deadline; the base stays held until the
/// agent has answered the base's last prompt, and one left unanswered when its caller gave up retires the helper.
/// See docs/specs/token-free-waiting/connector.md.
/// </summary>
internal sealed class AcpConnectorHelper : IConnectorHelper {
	private const int StderrTailLines = 12;
	private readonly AcpAgentDefinition _definition;
	private readonly InferenceProviderProfile _profile;
	private readonly string _folder;
	private readonly TimeProvider _time;
	private readonly Action<string> _log;
	private readonly AcpJsonRpcConnection _connection;
	private readonly Lock _gate = new();
	private readonly Queue<string> _stderr = new();
	private readonly HashSet<string> _found = new(StringComparer.Ordinal);
	// A turn in the base holds it alone; a fork holds it only while the agent copies the base.
	private readonly SemaphoreSlim _base = new(1, 1);
	private readonly TaskCompletionSource<long> _process = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private Task<Started>? _started;
	private volatile bool _failed;
	private IConnectorDialect? _dialect;

	public AcpConnectorHelper(AcpAgentDefinition definition, InferenceProviderProfile profile, string folder, TimeProvider time, Action<string> log) {
		_definition = definition;
		_profile = profile;
		_folder = folder;
		_time = time;
		_log = log;
		_connection = new AcpJsonRpcConnection(definition, folder, Log);
		_connection.ProcessStarted += started => _process.TrySetResult(started.Generation);
		_connection.ProcessStateChanged += change => {
			if (change.State == SupervisorState.Running) return;
			var exited = new IOException($"{definition.Name} stopped (exit code {change.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "none"}).");
			_process.TrySetException(exited);
			if (!_failed) Fail(exited);
		};
		_connection.ProtocolFaulted += (_, error) => Fail(error);
		_connection.RequestReceived += request => _ = _connection.RespondErrorAsync(request, -32601, AcpJsonRpcWire.NotServed(request.Method), null);
	}

	public bool Failed => _failed;

	public TimeSpan? CacheLifetime => Volatile.Read(ref _dialect)?.CacheLifetime;

	public async Task<ConnectorCallOutcome> CallAsync(ConnectorCallRequest request, CancellationToken ct) {
		using var deadline = new CancellationTokenSource(request.TimeLimit, _time);
		using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
		bool cold = Volatile.Read(ref _started) is null;
		try {
			var (root, profile, process) = await StartedAsync(limit.Token).ConfigureAwait(false);
			// The base is held only for each status read, so a connector that never comes holds no other call back.
			if (!Found(request.Tool)) {
				await AcpConnectorTurn.ReadyAsync(profile, request, token => BaseStatusAsync(root, profile, token), _time, limit.Token, ct).ConfigureAwait(false);
			}
			await _base.WaitAsync(limit.Token).ConfigureAwait(false);
			bool inBase = !Found(request.Tool);
			AcpConnectorSession session;
			try {
				session = inBase ? root : await OpenForkAsync(root, profile, process, limit.Token).ConfigureAwait(false);
			} catch {
				_base.Release();
				throw;
			}
			if (!inBase) _base.Release();
			var turn = new AcpConnectorTurn(session, profile, request, inBase, limit.Token);
			try {
				if (!inBase) await AcpConnectorTurn.ReadyAsync(profile, request, token => profile.Dialect.StatusAsync(session, token), _time, limit.Token, ct).ConfigureAwait(false);
				return await turn.RunAsync(cold || inBase).ConfigureAwait(false);
			} catch (OperationCanceledException) when (inBase) {
				RetireIfUnanswered(root);
				throw;
			} finally {
				if (turn.Found) lock (_gate) _found.Add(request.Tool);
				if (inBase) _ = ReleaseBaseAsync(root);
				else _ = session.Endpoint.CloseAsync();
			}
		} catch (ConnectorException ex) {
			return Failure(ex.Message, cold);
		} catch (OperationCanceledException) when (!ct.IsCancellationRequested) {
			return Failure($"The connector call passed its {AcpConnectorTurn.Seconds(request.TimeLimit)} s limit.", cold);
		} catch (AcpInferenceProfileException ex) {
			return Failure(ex.Message, cold);
		} catch (AcpRequestException ex) {
			return Failure($"{_definition.Name} rejected the call: {ex.Message}", cold);
		} catch (Exception ex) when (ex is IOException or InvalidOperationException) {
			Fail(ex);
			return Failure(Exited(), cold);
		}
	}

	public async Task<IReadOnlyList<ConnectorServer>> ListAsync(TimeSpan timeLimit, CancellationToken ct) {
		using var deadline = new CancellationTokenSource(timeLimit, _time);
		using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
		try {
			var (root, profile, _) = await StartedAsync(limit.Token).ConfigureAwait(false);
			return await BaseStatusAsync(root, profile, limit.Token).ConfigureAwait(false);
		} catch (OperationCanceledException) when (!ct.IsCancellationRequested) {
			throw new ConnectorException($"Listing the connectors passed its {AcpConnectorTurn.Seconds(timeLimit)} s limit.");
		} catch (Exception ex) when (ex is (IOException or InvalidOperationException) and not AcpRequestException) {
			Fail(ex);
			throw new ConnectorException(Exited());
		}
	}

	private bool Found(string tool) {
		lock (_gate) return _found.Contains(tool);
	}

	private async Task<IReadOnlyList<ConnectorServer>> BaseStatusAsync(AcpConnectorSession root, AcpConnectorProfile profile, CancellationToken ct) {
		await _base.WaitAsync(ct).ConfigureAwait(false);
		try {
			return await profile.Dialect.StatusAsync(root, ct).ConfigureAwait(false);
		} catch (OperationCanceledException) {
			RetireIfUnanswered(root);
			throw;
		} finally {
			_ = ReleaseBaseAsync(root);
		}
	}

	// The connection opens one session at a time, so a fork the agent leaves unanswered when the call gives up, at its
	// deadline or its caller's cancellation, blocks every later open: the helper is retired, and the next call builds a new one.
	private async Task<AcpConnectorSession> OpenForkAsync(
		AcpConnectorSession root, AcpConnectorProfile profile, AcpProcess process, CancellationToken limit) {
		Task<System.Text.Json.JsonElement>? forking = null;
		try {
			return await AcpConnectorSession.OpenAsync(process, endpoint => forking = endpoint.ForkFromAsync(root.Endpoint, SessionParameters(profile.Dialect)),
				profile, fork: true, limit).ConfigureAwait(false);
		} catch (OperationCanceledException) when (forking is { IsCompleted: false }) {
			Fail(new TimeoutException($"{_definition.Name} did not open a session before the call gave up."));
			throw;
		}
	}

	private JsonObject SessionParameters(IConnectorDialect dialect) {
		var parameters = AcpContent.Session(_folder, []);
		parameters["_meta"] = dialect.SessionMeta();
		return parameters;
	}

	/// <summary>How many sessions the helper's connection still routes to.</summary>
	internal int EndpointCount => _connection.EndpointCount;

	// The base is free once the agent has answered its last prompt, whether or not its caller waited for the answer.
	private async Task ReleaseBaseAsync(AcpConnectorSession root) {
		await root.Settled.ConfigureAwait(false);
		_base.Release();
	}

	// A base prompt its caller gave up on may never be answered, and would hold the base for good, so the helper is
	// retired: the next call builds a new one, and the agent is killed once this one's last call returns.
	private void RetireIfUnanswered(AcpConnectorSession root) {
		if (!root.Settled.IsCompleted) Fail(new TimeoutException($"{_definition.Name} had not answered a prompt when its caller gave up."));
	}

	private static ConnectorCallFailure Failure(string detail, bool cold) => new() { Detail = detail, Usage = null, Cold = cold };

	private Task<Started> StartedAsync(CancellationToken ct) {
		Task<Started> started;
		lock (_gate) {
			if (_started is null) {
				_started = StartAsync();
				// A start no caller waits for any more still ends in a failure someone observes.
				_ = _started.ContinueWith(failed => _ = failed.Exception, CancellationToken.None,
					TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
			}
			started = _started;
		}
		return started.WaitAsync(ct);
	}

	// Starting belongs to the helper, not to the call that asked first, so that call's cancellation can't break it.
	private async Task<Started> StartAsync() {
		try {
			Directory.CreateDirectory(_folder);
			_connection.Start();
			long generation = await _process.Task.ConfigureAwait(false);
			var initialized = await _connection.RequestAsync(
				"initialize", AcpTransientConnection.InitializeParameters(), generation, CancellationToken.None).ConfigureAwait(false);
			var features = AcpAgentFeatures.Read(initialized);
			string missing = !features.Fork ? "session fork" : !features.Close ? "session close" : "connector status check";
			var dialect = (features.Fork && features.Close ? ConnectorDialects.For(initialized) : null)
				?? throw new ConnectorException($"Connector calls through {_definition.Name} are not supported: it has no {missing}.");
			var profile = new AcpConnectorProfile(_definition.Id, _definition.Name, _profile, dialect);
			var process = new AcpProcess(_connection, generation);
			var root = await AcpConnectorSession.OpenAsync(
				process, endpoint => endpoint.CreateAsync(SessionParameters(dialect)), profile, fork: false, CancellationToken.None).ConfigureAwait(false);
			root.Endpoint.ReportHealthy();
			Volatile.Write(ref _dialect, dialect);
			return new Started(root, profile, process);
		} catch (Exception ex) {
			_failed = true;
			throw ex switch {
				ConnectorException => ex,
				AcpRequestException { Code: -32000 } =>
					new ConnectorException($"{_definition.Name} requires authentication. Open a session with it to sign in."),
				AcpInferenceProfileException => new ConnectorException(ex.Message),
				_ => new ConnectorException($"{_definition.Name} could not start the connector helper: {ex.Message}{Tail()}"),
			};
		}
	}

	private void Fail(Exception error) {
		_failed = true;
		Log($"connector helper failed: {error.Message}");
	}

	private string Exited() => $"{_definition.Name} exited during the call.{Tail()}";

	private string Tail() {
		lock (_stderr) return _stderr.Count == 0 ? "" : "\n" + string.Join('\n', _stderr);
	}

	private void Log(string line) {
		lock (_stderr) {
			_stderr.Enqueue(line);
			if (_stderr.Count > StderrTailLines) _stderr.Dequeue();
		}
		_log(line);
	}

	public async ValueTask DisposeAsync() {
		_failed = true;
		await _connection.DisposeAsync().ConfigureAwait(false);
		_process.TrySetCanceled();
	}

	private sealed record Started(AcpConnectorSession Base, AcpConnectorProfile Profile, AcpProcess Process);
}
