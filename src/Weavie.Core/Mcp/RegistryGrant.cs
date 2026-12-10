using Weavie.Core.Agents;
using Weavie.Core.Sessions;
using Weavie.Core.Usage;
using Weavie.Scripts;
using Weavie.Workflows;

namespace Weavie.Core.Mcp;

/// <summary>One caller's revocable credential on the session's registry, and how its calls are admitted.</summary>
public abstract class RegistryGrant : IAsyncDisposable {
	private readonly McpServer _server;
	private readonly Func<WorkflowStageCall?> _stage;
	private readonly CancellationTokenSource _lifetime = new();
	private readonly Lock _gate = new();
	private readonly HashSet<TaskCompletionSource> _responses = [];
	private readonly HashSet<TaskCompletionSource> _calls = [];
	private int _disposed;

	private protected RegistryGrant(McpServer server, AgentSessionCredential credential, Func<WorkflowStageCall?> stage, ISessionPeers sessions) {
		_server = server;
		Credential = credential;
		_stage = stage;
		Sessions = sessions;
		Lifetime = _lifetime.Token;
	}

	/// <summary>The credential advertised only to the caller.</summary>
	public AgentSessionCredential Credential { get; }

	internal abstract AgentBlockChannel Channel { get; }
	internal abstract IRegistryCallLog Calls { get; }
	internal ISessionPeers Sessions { get; }
	internal CancellationToken Lifetime { get; }
	internal bool Live => Volatile.Read(ref _disposed) == 0;

	/// <summary>
	/// Whether the pinFinding schema this caller last listed had plain spoken sentences, so a pin is checked against the
	/// tool the agent was given rather than a setting changed since it started.
	/// </summary>
	internal bool ListedSay { get; set; }
	internal IModelAccount Account => _server.ModelAccount;
	internal virtual ModelDispatch Caller(WorkflowStageCall? stage) => new(Account, stage is null ? UsageOwner.Outside
		: new(stage.Execution.RunId, stage.Execution.Visit), "Tool");
	internal WorkflowStageCall? CaptureStage() => _stage();

	/// <summary>Whether this caller may hold a WebSocket open, which also receives the editor's notifications.</summary>
	internal abstract bool Connects { get; }

	/// <summary>Whether this caller may consult another agent; one running headless for another agent's session may not.</summary>
	internal abstract bool Consults { get; }

	/// <summary>Whether revoking this credential waits for the calls it admitted to finish.</summary>
	private protected abstract bool DrainsOnRevoke { get; }

	/// <summary>Admits one call, atomically with revocation; dispose the result when the call is answered.</summary>
	internal IDisposable Admit() {
		lock (_gate) {
			if (!Live) throw new ToolUnavailableException("This conversation has ended.");
			var call = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			_calls.Add(call);
			return new Admission(this, call);
		}
	}

	/// <summary>Outstanding completion replies; read after revocation to drain before closing the caller.</summary>
	public Task CompletionResponses {
		get { lock (_gate) return Task.WhenAll(_responses.Select(response => response.Task)); }
	}

	internal TaskCompletionSource BeginCompletionResponse() {
		lock (_gate) {
			if (!Live) throw new ToolUnavailableException("This conversation has ended.");
			var response = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			_responses.Add(response);
			return response;
		}
	}

	internal void EndCompletionResponse(TaskCompletionSource response) {
		lock (_gate) {
			response.TrySetResult();
			_responses.Remove(response);
		}
	}

	/// <summary>Refuses new calls and cancels work admitted through this credential.</summary>
	public async ValueTask DisposeAsync() {
		lock (_gate) {
			if (!Live) return;
			Volatile.Write(ref _disposed, 1);
		}
		_server.RemoveGrant(this);
		Revoked();
		await _lifetime.CancelAsync().ConfigureAwait(false);
		if (DrainsOnRevoke) {
			Task admitted;
			lock (_gate) admitted = Task.WhenAll(_calls.Select(call => call.Task));
			await admitted.ConfigureAwait(false);
		}
		_lifetime.Dispose();
		GC.SuppressFinalize(this);
	}

	private sealed class Admission(RegistryGrant grant, TaskCompletionSource call) : IDisposable {
		public void Dispose() {
			lock (grant._gate) grant._calls.Remove(call);
			call.TrySetResult();
		}
	}

	/// <summary>Releases what the caller left pending once no call can be admitted.</summary>
	private protected abstract void Revoked();
}
