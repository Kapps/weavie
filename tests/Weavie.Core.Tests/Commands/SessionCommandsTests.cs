using Weavie.Core.Commands;
using Weavie.Core.Sessions;
using Xunit;

namespace Weavie.Core.Tests;

/// <summary>
/// <see cref="SessionCommands"/>: declarations register with the right run location, and Core handlers
/// parse arguments and route to the <see cref="ISessionHost"/>.
/// </summary>
public sealed class SessionCommandsTests {
	[Fact]
	public void Register_AddsSessionCommands_WithExpectedRunLocations() {
		var registry = new CommandRegistry();
		SessionCommands.Register(registry);

		Assert.True(registry.TryGet(SessionCommands.NewSession, out var newDef));
		Assert.Equal(CommandLocation.Core, newDef!.RunsIn);
		Assert.True(registry.TryGet(SessionCommands.SubmitNewSession, out var submitDef));
		Assert.Equal(CommandLocation.Web, submitDef!.RunsIn);
		Assert.Equal(CommandOwner.Client, submitDef.Owner);
		Assert.False(submitDef.ShowInPalette);
		var submitBinding = Assert.Single(submitDef.DefaultKeybindings);
		Assert.Equal("Shift+Enter", submitBinding.Key);
		Assert.Equal("newSessionPromptFocused", submitBinding.When);
		Assert.True(submitDef.KeybindingsActiveInModal);
		Assert.True(registry.TryGet(SessionCommands.PasteNewSession, out var pasteDef));
		Assert.Equal(CommandLocation.Web, pasteDef!.RunsIn);
		Assert.Equal(CommandOwner.Client, pasteDef.Owner);
		Assert.False(pasteDef.ShowInPalette);
		var pasteBinding = Assert.Single(pasteDef.DefaultKeybindings);
		Assert.Equal("$mod+v", pasteBinding.Key);
		Assert.Equal("newSessionPromptFocused && !browserShell", pasteBinding.When);
		Assert.True(pasteDef.KeybindingsActiveInModal);
		Assert.Equal(pasteDef.ExecutionLane, submitDef.ExecutionLane);
		Assert.True(registry.TryGet(SessionCommands.ForkSession, out var forkDef));
		Assert.Equal(CommandLocation.Core, forkDef!.RunsIn);
		Assert.True(registry.TryGet(SessionCommands.LoadSession, out var loadDef));
		Assert.Equal(CommandLocation.Core, loadDef!.RunsIn);
		Assert.True(registry.TryGet(SessionCommands.UnloadSession, out var unloadDef));
		Assert.Equal(CommandLocation.Core, unloadDef!.RunsIn);
		Assert.True(registry.TryGet(SessionCommands.DeleteSession, out var deleteDef));
		Assert.Equal(CommandLocation.Core, deleteDef!.RunsIn);
		// The delete confirm runs in the web (shows the dialog); raw delete is core/MCP.
		Assert.True(registry.TryGet(SessionCommands.DeleteSessionPrompt, out var deletePromptDef));
		Assert.Equal(CommandLocation.Web, deletePromptDef!.RunsIn);
		Assert.True(registry.TryGet(SessionCommands.NextSession, out var nextDef));
		Assert.Equal(CommandLocation.Web, nextDef!.RunsIn);
		Assert.True(registry.TryGet(SessionCommands.PrevSession, out _));
		Assert.True(registry.TryGet(SessionCommands.ShowSessions, out var showDef));
		Assert.Equal(CommandLocation.Web, showDef!.RunsIn);
		Assert.True(registry.TryGet(SessionCommands.ToggleSessionPanel, out var panelDef));
		Assert.Equal(CommandLocation.Web, panelDef!.RunsIn);
		Assert.Contains("switch session", panelDef.Aliases);
		Assert.True(registry.TryGet(SessionCommands.PinSessionPanel, out var pinDef));
		Assert.Equal(CommandLocation.Web, pinDef!.RunsIn);
		Assert.True(registry.TryGet(SessionCommands.ToggleParkedSessions, out var parkedDef));
		Assert.Equal(CommandLocation.Web, parkedDef!.RunsIn);
		// The remote agent registry lives on the user's device, so an agent's add or disconnect runs on its page.
		Assert.True(registry.TryGet(SessionCommands.ConnectRemote, out var connectDef));
		Assert.Equal((CommandLocation.Web, CommandOwner.Client), (connectDef!.RunsIn, connectDef.Owner));
		Assert.True(registry.TryGet(SessionCommands.DisconnectRemote, out var disconnectDef));
		Assert.Equal((CommandLocation.Web, CommandOwner.Client), (disconnectDef!.RunsIn, disconnectDef.Owner));
		Assert.False(disconnectDef.ShowInPalette);
	}

	[Fact]
	public void Register_SelectSessionByIndex_HasNineShiftBindings() {
		var registry = new CommandRegistry();
		SessionCommands.Register(registry);

		Assert.True(registry.TryGet(SessionCommands.SelectSessionByIndex, out var select));
		Assert.Equal(CommandLocation.Web, select!.RunsIn);
		Assert.False(select.ShowInPalette);
		Assert.Equal(9, select.DefaultKeybindings.Count);
		Assert.Equal("ctrl+Shift+1", select.DefaultKeybindings[0].Key);
		Assert.Equal("{\"index\":1}", select.DefaultKeybindings[0].ArgsJson);
		Assert.Equal("ctrl+Shift+9", select.DefaultKeybindings[8].Key);
		Assert.Equal("{\"index\":9}", select.DefaultKeybindings[8].ArgsJson);
	}

	[Fact]
	public void Register_NextPrevSession_AdvertiseAvailabilityWithoutGuardingFallbackBindings() {
		var registry = new CommandRegistry();
		SessionCommands.Register(registry);

		Assert.True(registry.TryGet(SessionCommands.NextSession, out var next));
		Assert.True(registry.TryGet(SessionCommands.PrevSession, out var prev));

		// The command guard advertises whether the rail can step without changing the binding's focus behavior:
		// ctrl+Tab can still fall through from a lone editor tab to a different session. Literal ctrl (not $mod)
		// keeps the chord off macOS's Cmd+Tab.
		Assert.Equal("sessionStepAvailable", next!.When);
		Assert.Equal("sessionStepAvailable", prev!.When);

		var nextBinding = Assert.Single(next.DefaultKeybindings);
		Assert.Equal("ctrl+Tab", nextBinding.Key);
		Assert.Equal(string.Empty, nextBinding.When);

		var prevBinding = Assert.Single(prev.DefaultKeybindings);
		Assert.Equal("ctrl+Shift+Tab", prevBinding.Key);
		Assert.Equal(string.Empty, prevBinding.When);
	}

	[Fact]
	public async Task NewSession_ParsesArgs_AndInvokesHost() {
		var (dispatcher, host) = NewWired();

		var result = await dispatcher.InvokeAsync(
			SessionCommands.NewSession,
			"{\"branch\":\"feature\",\"base\":\"main\",\"prompt\":\"do it\",\"attachments\":[{\"id\":\"image-1\",\"mime\":\"image/png\",\"dataB64\":\"iVBORw==\"}],\"agentProviderId\":\"acp\"}",
			CancellationToken.None);

		Assert.True(result.Ok);
		Assert.Equal("feature", host.LastNew?.Branch);
		Assert.Equal("main", host.LastNew?.Base);
		Assert.Equal("do it", host.LastNew?.Prompt);
		Assert.Equal("acp", host.LastNew?.AgentProviderId);
		var attachment = Assert.Single(host.LastNew!.Attachments);
		Assert.Equal("image-1", attachment.Id);
		Assert.Equal("image/png", attachment.Mime);
		Assert.Equal("iVBORw==", attachment.DataB64);
	}

	[Fact]
	public async Task NewSession_NoArgs_PassesNulls() {
		var (dispatcher, host) = NewWired();

		await dispatcher.InvokeAsync(SessionCommands.NewSession, null, CancellationToken.None);

		Assert.NotNull(host.LastNew);
		Assert.Null(host.LastNew!.Branch);
		Assert.Null(host.LastNew.Base);
		Assert.Null(host.LastNew.Prompt);
		Assert.Empty(host.LastNew.Attachments);
	}

	[Theory]
	[InlineData("{\"attachments\":null}")]
	[InlineData("{\"attachments\":{}}")]
	[InlineData("{\"attachments\":[null]}")]
	[InlineData("{\"attachments\":[{\"id\":\"image-1\",\"mime\":\"image/png\"}]}")]
	[InlineData("{\"attachments\":[{\"id\":1,\"mime\":\"image/png\",\"dataB64\":\"AA==\"}]}")]
	public async Task NewSession_MalformedAttachment_FailsWithoutInvokingHost(string argsJson) {
		var (dispatcher, host) = NewWired();

		var result = await dispatcher.InvokeAsync(SessionCommands.NewSession, argsJson, CancellationToken.None);

		Assert.False(result.Ok);
		Assert.Contains("attachment", result.Error, StringComparison.OrdinalIgnoreCase);
		Assert.Null(host.LastNew);
	}

	[Fact]
	public async Task Fork_And_Unload_InvokeHost() {
		var (dispatcher, host) = NewWired();

		await dispatcher.InvokeAsync(SessionCommands.ForkSession, "{\"handoff\":\"context here\"}", CancellationToken.None);
		await dispatcher.InvokeAsync(SessionCommands.UnloadSession, "{\"id\":\"abcd\"}", CancellationToken.None);

		Assert.Equal("context here", host.LastFork?.Handoff);
		Assert.True(host.UnloadCalled);
		Assert.Equal("abcd", host.LastUnloadedId);
	}

	[Fact]
	public async Task StopSetup_And_RunSetup_InvokeHost() {
		var (dispatcher, host) = NewWired();

		await dispatcher.InvokeAsync(SessionCommands.StopSetup, "{\"id\":\"abcd\"}", CancellationToken.None);
		await dispatcher.InvokeAsync(SessionCommands.RunSetup, "{\"id\":\"efgh\"}", CancellationToken.None);

		Assert.Equal("abcd", host.LastStoppedSetup);
		Assert.Equal("efgh", host.LastRunSetup);
	}

	[Fact]
	public async Task PreparedCommand_DefersEndpointDestructionUntilAfterItsReply() {
		var (dispatcher, host) = NewWired();

		var execution = await dispatcher.PrepareAsync(
			SessionCommands.UnloadSession,
			"{\"id\":\"abcd\"}",
			CancellationToken.None);

		Assert.True(host.UnloadCalled);
		Assert.False(host.AfterReplyRan);
		await execution.CompleteAsync(CancellationToken.None);
		Assert.True(host.AfterReplyRan);
	}

	[Fact]
	public async Task Load_ParsesId_AndInvokesHost() {
		var (dispatcher, host) = NewWired();

		await dispatcher.InvokeAsync(SessionCommands.LoadSession, "{\"id\":\"wxyz\"}", CancellationToken.None);

		Assert.True(host.LoadCalled);
		Assert.Equal("wxyz", host.LastLoadedId);
	}

	[Fact]
	public async Task OpenHome_InvokesHost() {
		var (dispatcher, host) = NewWired();

		await dispatcher.InvokeAsync(SessionCommands.OpenHomeSession, "{}", CancellationToken.None);

		Assert.True(host.OpenHomeCalled);
	}

	[Theory]
	[InlineData("{\"id\":\"abcd\",\"name\":\"Front door\"}", "abcd", "Front door")]
	[InlineData("{\"name\":\"\"}", null, "")]
	[InlineData("{\"id\":\"abcd\"}", "abcd", null)]
	public async Task Rename_ParsesId_AndTellsABlankNameFromNone(string args, string? id, string? name) {
		var (dispatcher, host) = NewWired();

		await dispatcher.InvokeAsync(SessionCommands.RenameSession, args, CancellationToken.None);

		Assert.Equal((id, name), host.LastRename);
	}

	[Fact]
	public async Task Delete_ParsesId_AndForce() {
		var (dispatcher, host) = NewWired();

		await dispatcher.InvokeAsync(SessionCommands.DeleteSession, "{\"id\":\"abcd\",\"force\":true,\"reason\":\"PR merged\"}", CancellationToken.None);

		Assert.True(host.DeleteCalled);
		Assert.Equal("abcd", host.LastDeletedId);
		Assert.True(host.LastDeleteForce);
		Assert.Equal("PR merged", host.LastDeleteReason);
	}

	[Fact]
	public async Task Delete_ConfirmedAsKeepingItsFolder_AsksForThatOnly() {
		var (dispatcher, host) = NewWired();

		await dispatcher.InvokeAsync(SessionCommands.DeleteSession, "{\"id\":\"abcd\",\"force\":true,\"keepFolder\":true}", CancellationToken.None);

		Assert.Equal(SessionDeleteConsent.KeepFolder, host.LastDeleteConsent);
	}

	[Fact]
	public async Task Delete_NoForce_DefaultsFalse_AndCoercesStringForce() {
		var (dispatcher, host) = NewWired();

		await dispatcher.InvokeAsync(SessionCommands.DeleteSession, "{\"id\":\"a\"}", CancellationToken.None);
		Assert.False(host.LastDeleteForce);

		// Embedded Claude sends scalars as JSON strings; "true" must coerce to a boolean.
		await dispatcher.InvokeAsync(SessionCommands.DeleteSession, "{\"id\":\"a\",\"force\":\"true\"}", CancellationToken.None);
		Assert.True(host.LastDeleteForce);
	}

	[Fact]
	public async Task Delete_Classify_RoutesToClassify_NotDelete_AndReturnsPayload() {
		var (dispatcher, host) = NewWired();

		var result = await dispatcher.InvokeAsync(
			SessionCommands.DeleteSession, "{\"id\":\"abcd\",\"classify\":true}", CancellationToken.None);

		Assert.True(host.ClassifyCalled);
		Assert.Equal("abcd", host.LastClassifiedId);
		Assert.False(host.DeleteCalled);
		Assert.True(result.Ok);
		Assert.Equal("{\"state\":\"clean\",\"label\":\"x\"}", result.DataJson);
	}

	private static (CommandDispatcher Dispatcher, FakeSessionHost Host) NewWired() {
		var registry = new CommandRegistry();
		SessionCommands.Register(registry);
		var dispatcher = new CommandDispatcher(registry);
		var host = new FakeSessionHost();
		SessionCommands.RegisterHandlers(dispatcher, host);
		return (dispatcher, host);
	}

	private sealed class FakeSessionHost : ISessionHost {
		public NewSessionRequest? LastNew { get; private set; }

		public ForkSessionRequest? LastFork { get; private set; }

		public string? LastLoadedId { get; private set; }

		public bool LoadCalled { get; private set; }

		public bool OpenHomeCalled { get; private set; }

		public (string? Id, string? Name)? LastRename { get; private set; }

		public string? LastStoppedSetup { get; private set; }

		public string? LastRunSetup { get; private set; }

		public string? LastUnloadedId { get; private set; }

		public bool UnloadCalled { get; private set; }

		public bool AfterReplyRan { get; private set; }

		public string? LastDeletedId { get; private set; }

		public bool LastDeleteForce { get; private set; }

		public SessionDeleteConsent LastDeleteConsent { get; private set; }

		public bool DeleteCalled { get; private set; }

		public string? LastDeleteReason { get; private set; }

		public Task<CommandResult> NewSessionAsync(NewSessionRequest request, CancellationToken ct = default) {
			LastNew = request;
			return Task.FromResult(CommandResult.Success("created"));
		}

		public Task<CommandResult> ForkSessionAsync(ForkSessionRequest request, CancellationToken ct = default) {
			LastFork = request;
			return Task.FromResult(CommandResult.Success("forked"));
		}

		public Task<CommandResult> RecreateSessionAsync(
			string? sessionId, string? agentProviderId, bool stopBackgroundWork, CommandInvocationContext context, CancellationToken ct) =>
			Task.FromResult(CommandResult.Success());

		public Task<CommandResult> ReloadSessionAsync(
			string? sessionId, bool stopBackgroundWork, CommandInvocationContext context, CancellationToken ct = default) =>
			Task.FromResult(CommandResult.Success());

		public Task<CommandResult> CancelOperationAsync(string? operationId) => Task.FromResult(CommandResult.Success());

		public Task<CommandResult> LoadSessionAsync(string? sessionId, bool clearCorruptReview, CancellationToken ct = default) {
			LoadCalled = true;
			LastLoadedId = sessionId;
			return Task.FromResult(CommandResult.Success("loaded"));
		}

		public Task<CommandResult> OpenHomeSessionAsync(CancellationToken ct = default) {
			OpenHomeCalled = true;
			return Task.FromResult(CommandResult.Success("opened"));
		}

		public Task<CommandResult> ForgetRepoAsync(string? repo, CancellationToken ct = default) =>
			Task.FromResult(CommandResult.Success("forgot"));

		public Task<CommandResult> RenameSessionAsync(string? sessionId, string? name, CancellationToken ct = default) {
			LastRename = (sessionId, name);
			return Task.FromResult(CommandResult.Success("renamed"));
		}

		public Task<CommandResult> StopSetupAsync(string? sessionId) {
			LastStoppedSetup = sessionId;
			return Task.FromResult(CommandResult.Success("stopped"));
		}

		public Task<CommandResult> RunSetupAsync(string? sessionId, CancellationToken ct = default) {
			LastRunSetup = sessionId;
			return Task.FromResult(CommandResult.Success("running"));
		}

		public Task<CommandResult> UnloadSessionAsync(
			string? sessionId,
			bool stopBackgroundWork,
			bool pauseScripts,
			CommandInvocationContext context,
			CancellationToken ct = default) {
			UnloadCalled = true;
			LastUnloadedId = sessionId;
			context.AfterReply(_ => {
				AfterReplyRan = true;
				return Task.CompletedTask;
			});
			return Task.FromResult(CommandResult.Success("unloaded"));
		}

		public Task<CommandResult> DeleteSessionAsync(SessionDeleteRequest request, CommandInvocationContext context, CancellationToken ct = default) {
			DeleteCalled = true;
			LastDeletedId = request.Id;
			LastDeleteForce = request.Consent == SessionDeleteConsent.LoseWork;
			LastDeleteConsent = request.Consent;
			LastDeleteReason = request.Reason;
			return Task.FromResult(CommandResult.Success("deleted"));
		}

		public bool ClassifyCalled { get; private set; }

		public string? LastClassifiedId { get; private set; }

		public Task<CommandResult> ClassifyDeleteAsync(string? sessionId, CancellationToken ct = default) {
			ClassifyCalled = true;
			LastClassifiedId = sessionId;
			return Task.FromResult(CommandResult.Success(null, "{\"state\":\"clean\",\"label\":\"x\"}"));
		}
	}
}
