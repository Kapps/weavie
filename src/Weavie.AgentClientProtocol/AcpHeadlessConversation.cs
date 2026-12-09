using System.Text.Json.Nodes;
using Weavie.Core.Agents;
using Weavie.Core.Configuration;
using Weavie.Core.Sessions;

namespace Weavie.AgentClientProtocol;

/// <summary>
/// A conversation with no pane, for work another provider's session hands this agent. A process opens the agent's
/// session and lives until the turn it takes ends; the next turn continues that session in a new process, with the
/// controls set so far applied again. See docs/specs/agent-consultation.md.
/// </summary>
internal sealed class AcpHeadlessConversation : IHeadlessAgentConversation {
	private readonly Func<AcpAgentDefinition> _definition;
	private readonly AcpControlStore _defaults;
	private readonly AgentHeadlessOpening _opening;
	private readonly Lock _gate = new();
	// One at a time opens the process, sets its controls, or runs a turn on it.
	private readonly SemaphoreSlim _process = new(1, 1);
	private readonly TaskCompletionSource<AgentConversationOutcome> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly CancellationTokenSource _lifetime = new();
	private readonly Dictionary<string, string> _applied = new(StringComparer.Ordinal);
	private CancellationTokenSource? _turnStop;
	private AcpConsultClient? _client;
	private AcpAgentFeatures _features = AcpAgentFeatures.None;
	private IReadOnlyList<AgentControlAxis> _axes = [];
	private Task _turn = Task.CompletedTask;
	private string? _sessionId;
	private string _lastReply = "";
	private int _disposed;

	private AcpHeadlessConversation(Func<AcpAgentDefinition> definition, AcpControlStore defaults, AgentHeadlessOpening opening) {
		_definition = definition;
		_defaults = defaults;
		_opening = opening;
		_sessionId = opening.SessionId;
		View = opening.Output.View(definition().Id, Id);
	}

	public string Id { get; } = Guid.NewGuid().ToString("N");
	public ConversationView View { get; }
	public AgentControlState ControlState => new() { Ready = true, Rewindable = false, Axes = Volatile.Read(ref _axes), Slash = [] };
	public Task<AgentConversationOutcome> Completion => _completion.Task;
	public string SessionId => Volatile.Read(ref _sessionId)!;
	public string LastReply => Volatile.Read(ref _lastReply);

	public bool Settled {
		get { lock (_gate) return _turn.IsCompleted; }
	}

	/// <summary>Opens the agent's session, new or continued, on the conversation's first process.</summary>
	public static async Task<IHeadlessAgentConversation> OpenAsync(
		Func<AcpAgentDefinition> definition, AcpControlStore defaults, AgentHeadlessOpening opening, CancellationToken ct) {
		var conversation = new AcpHeadlessConversation(definition, defaults, opening);
		try {
			await conversation.WithProcessAsync(_ => Task.CompletedTask, ct).ConfigureAwait(false);
			return conversation;
		} catch {
			await conversation.DisposeAsync().ConfigureAwait(false);
			throw;
		}
	}

	public void Submit(AgentTurnSubmission submission) {
		ArgumentNullException.ThrowIfNull(submission);
		lock (_gate) {
			if (_completion.Task.IsCompleted) throw new InvalidOperationException("The headless conversation has ended.");
			var previous = _turn;
			_turn = Task.Run(async () => {
				await previous.ConfigureAwait(false);
				await RunTurnAsync(submission).ConfigureAwait(false);
			});
		}
	}

	public void Interrupt() {
		lock (_gate) _turnStop?.Cancel();
	}

	public Task ApplyControlsAsync(IReadOnlyList<AgentControlValue> values) {
		ArgumentNullException.ThrowIfNull(values);
		return values.Count == 0 ? Task.CompletedTask : WithProcessAsync(async client => {
			foreach (var value in values) {
				await client.Connection.SetControlAsync(value.Axis, value.Value, _lifetime.Token).ConfigureAwait(false);
				_applied[value.Axis] = value.Value;
			}
			Volatile.Write(ref _axes, client.Connection.Controls);
		}, _lifetime.Token);
	}

	public Task<IAgentConversation> ForkAsync(AgentConversationBinding binding, CancellationToken ct) =>
		throw new InvalidOperationException($"A conversation on {_definition().Name} has no pane and can't be forked.");

	public Task WhenIdleAsync(CancellationToken ct) {
		lock (_gate) return _turn.WaitAsync(ct);
	}

	public async ValueTask DisposeAsync() {
		if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
		_completion.TrySetResult(new("closed", null));
		await _lifetime.CancelAsync().ConfigureAwait(false);
		await _process.WaitAsync().ConfigureAwait(false);
		try {
			await CloseProcessAsync().ConfigureAwait(false);
		} finally {
			_process.Release();
		}
		_opening.Events.Observe(new AgentConversationRemoved(Id));
	}

	private async Task RunTurnAsync(AgentTurnSubmission submission) {
		CancellationTokenSource stop;
		lock (_gate) stop = _turnStop = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
		bool submitted = false;
		try {
			await WithProcessAsync(async client => {
				submitted = true;
				_opening.Events.Observe(new AgentConversationEvent(Id, new AgentPromptSubmitted(SessionId, submission.Text)));
				try {
					using var accounting = _opening.Binding.Tools.BeginTurn(submission, true).Enter();
					var (stopReason, _) = await client.Connection.PromptAsync(Prompt(submission), stop.Token).ConfigureAwait(false);
					if (stopReason != "end_turn") throw new AcpProtocolException($"{client.Connection.Definition.Name} stopped with '{stopReason}'.");
				} finally {
					Volatile.Write(ref _lastReply, client.Reply);
					await CloseProcessAsync().ConfigureAwait(false);
					_opening.Events.Observe(new AgentConversationEvent(Id, new AgentTurnStopped(WillResume: false)));
				}
			}, stop.Token).ConfigureAwait(false);
		} catch (OperationCanceledException) when (stop.IsCancellationRequested) {
			// Interrupted or closed: the turn is over and the session stays for the next one.
		} catch (Exception ex) {
			_completion.TrySetResult(new("failed", ex));
		} finally {
			// A turn that never reached the agent ends the session's wait for it.
			if (!submitted) _opening.Events.Observe(new AgentConversationEvent(Id, new AgentSubmissionsDropped()));
			lock (_gate) _turnStop = null;
			stop.Dispose();
		}
	}

	// Runs <paramref name="use"/> on the live process, opening one on the agent's session first when none is.
	private async Task WithProcessAsync(Func<AcpConsultClient, Task> use, CancellationToken ct) {
		await _process.WaitAsync(ct).ConfigureAwait(false);
		try {
			await use(_client ?? await OpenProcessAsync(ct).ConfigureAwait(false)).ConfigureAwait(false);
		} finally {
			_process.Release();
		}
	}

	private async Task<AcpConsultClient> OpenProcessAsync(CancellationToken ct) {
		var definition = _definition();
		AcpConsultClient client;
		try {
			client = AcpConsultClient.Start(definition, _opening.Workspace, () => _opening.Settings.RequireBool(AgentSettings.AllowAllPermissions));
		} catch (Exception ex) when (AcpTransientConnection.IsStartFailure(ex)) {
			throw new InvalidOperationException($"{definition.Name} could not be started: {ex.Message}", ex);
		}
		var connection = client.Connection;
		try {
			var features = AcpAgentFeatures.Read(await connection.InitializeAsync(ct).ConfigureAwait(false));
			var servers = AcpContent.RegistryServers(features.HttpMcp, _opening.Registry.StreamableHttpUrl, _opening.Binding.Tools.Credential.Token);
			if (_sessionId is { } sessionId) {
				await connection.RestoreSessionAsync(_opening.Workspace, sessionId, servers, features, ct).ConfigureAwait(false);
				client.Reset();
			} else {
				await connection.OpenSessionAsync(_opening.Workspace, servers, ct).ConfigureAwait(false);
				Volatile.Write(ref _sessionId, connection.SessionId);
			}
			await ApplyControlsAsync(connection, definition, ct).ConfigureAwait(false);
			_features = features;
			Volatile.Write(ref _axes, connection.Controls);
			return _client = client;
		} catch (AcpAuthenticationRequiredException) {
			await client.DisposeAsync().ConfigureAwait(false);
			throw new InvalidOperationException(connection.AuthenticationRequired);
		} catch (Exception ex) when (ex is IOException or AcpProtocolException) {
			throw await connection.FailureAsync($"{definition.Name} didn't open its conversation", ex).ConfigureAwait(false);
		} catch {
			await client.DisposeAsync().ConfigureAwait(false);
			throw;
		}
	}

	// The user's defaults for this provider, then what the owner set over them; the model first, since options depend on it.
	// A saved option the model in effect doesn't offer doesn't apply; a saved mode that is gone stops the conversation.
	private async Task ApplyControlsAsync(AcpTransientConnection connection, AcpAgentDefinition definition, CancellationToken ct) {
		var pending = new Dictionary<string, string>(_defaults.Resolve(definition.Id), StringComparer.Ordinal);
		foreach (var (axis, value) in _applied) pending[axis] = value;
		while (connection.Controls.OrderBy(control => control.Category != "model").FirstOrDefault(control => pending.ContainsKey(control.Id)) is { } control) {
			pending.Remove(control.Id, out string? value);
			if (_applied.ContainsKey(control.Id) || control.Options.Any(option => option.Id == value)) {
				await connection.SetControlAsync(control.Id, value!, ct).ConfigureAwait(false);
			} else if (control.Category == "mode") {
				throw new AgentControlException(
					$"{definition.Name} no longer offers your saved '{control.Id}' value '{value}'; it offers "
					+ $"{string.Join(", ", control.Options.Select(option => option.Id))}. Choose one in a {definition.Name} session, then resume.");
			}
		}
	}

	private async Task CloseProcessAsync() {
		if (Interlocked.Exchange(ref _client, null) is { } client) await client.DisposeAsync().ConfigureAwait(false);
	}

	// A command stays the first block, which is how agents recognize it; the owner's turn context follows as the assistant's.
	private JsonArray Prompt(AgentTurnSubmission submission) {
		var blocks = new JsonArray(AcpContent.Text(submission.Text));
		foreach (var image in submission.Attachments.OfType<AgentInputAttachment.Image>()) {
			if (!_features.Images) throw new AcpProtocolException($"{_definition().Name} does not accept image prompts.");
			blocks.Add((JsonNode)AcpContent.Image(image.Mime, Convert.ToBase64String(_opening.FileSystem.ReadAllBytes(image.Path))));
		}
		if ((submission.Kind != AgentTurnSubmissionKind.ProviderCommand || submission.CarriesTurnContext)
			&& _opening.Binding.TurnContext.Compose() is { Length: > 0 } context) {
			blocks.Add((JsonNode)AcpContent.AssistantText(context));
		}
		return blocks;
	}
}
