using System.Text.Json;
using Weavie.AgentClientProtocol;
using Weavie.Core.Connectors;
using Weavie.Core.FileSystem;
using Weavie.Core.Inference;
using Weavie.Core.Sessions;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class AcpConnectorTests : IAsyncLifetime {
	private const string Echo = "mcp__fake__echo";
	private const string BasePrompt = "prompt s1 model=haiku effort=low mode=default";
	private static readonly InferenceProviderProfile Profile = new() { Model = "haiku", Effort = "low", FastMode = InferenceFastMode.Inherit };
	private readonly TempDirectory _root = new("weavie-acp-connector-tests");
	private IConnectorHelper? _helper;

	private string StateFile => Path.Combine(_root.Path, "state.json");

	private IConnectorHelper Helper => _helper ??= Open(TimeProvider.System);

	public Task InitializeAsync() {
		State("""{"connectingPolls":0}""");
		return Task.CompletedTask;
	}

	public async Task DisposeAsync() {
		if (_helper is not null) await _helper.DisposeAsync();
		_root.Dispose();
	}

	[Fact]
	public async Task FirstCallRunsToItsEndInTheBaseAndLaterCallsForkWithTheProfileAndCancelAtTheResult() {
		var first = Assert.IsType<ConnectorCallSuccess>(await Call(Echo, """{"q":1}"""));
		var second = Assert.IsType<ConnectorCallSuccess>(await Call(Echo, """{"q":2}"""));

		Assert.True(first.Cold);
		Assert.False(second.Cold);
		Assert.Equal("echo {\"q\":1}", first.Result);
		Assert.Equal("echo {\"q\":2}", second.Result);
		Assert.Equal(0, second.OtherContent);
		await LoggedAsync("close s2");
		var tokens = new InferenceUsage { TotalTokens = 27607, InputTokens = 2, OutputTokens = 73, CachedInputTokens = 27532, CachedWriteTokens = 0 };
		Assert.Equal(new ConnectorUsage(tokens, new ConnectorCost(0.0003m, "USD"), "haiku"), first.Usage);
		// A fork's prompt reports its own tokens; its cost reading continues the base's balance, so it has no price.
		Assert.Equal(new ConnectorUsage(tokens, null, "haiku"), second.Usage);
		string[] log = Log();
		Assert.Contains("open s2 from=s1", log);
		Assert.Contains(BasePrompt, log);
		Assert.Contains("prompt s2 model=haiku effort=low mode=default", log);
		Assert.Contains("permission s2 allow", log);
		Assert.InRange(Array.IndexOf(log, "cancel s2"), 0, Array.IndexOf(log, "close s2") - 1);
		Assert.DoesNotContain("close s1", log);
		Assert.DoesNotContain("cancel s1", log);
	}

	[Fact]
	public async Task WaitsWhileTheConnectorConnects() {
		State("""{"connectingPolls":3}""");

		Assert.IsType<ConnectorCallSuccess>(await Call(Echo, "{}"));
	}

	// Flaked 2026-12-05 01:43 UTC (https://github.com/kapps/weavie/actions/runs/47461889266): the 1 s limit landed in a status
	// read, not the poll delay. The deadline names the last status seen.
	[Fact]
	public async Task FailsAtTheDeadlineWhileStillConnecting() {
		var time = OpenOnManualClock();
		State("""{"server":"connecting"}""");
		var call = Call(Echo, "{}", TimeSpan.FromSeconds(1));
		await PollingAsync(time);

		time.Advance(TimeSpan.FromSeconds(1));

		var failure = Assert.IsType<ConnectorCallFailure>(await Answered(call));
		Assert.Equal("Connector 'fake' was still connecting after 1 s.", failure.Detail);
		Assert.Null(failure.Usage);
		Assert.DoesNotContain(Log(), line => line.StartsWith("prompt", StringComparison.Ordinal));
	}

	[Fact]
	public async Task DeadlineDuringAStatusRead_ReportsTheLastObservedConnectorState() {
		using var limit = new CancellationTokenSource();
		var request = new ConnectorCallRequest(Echo, default, TimeSpan.FromSeconds(1));
		var profile = new AcpConnectorProfile("fake-acp", "Fake ACP", Profile, ClaudeConnectorDialect.Instance);
		int reads = 0;
		Task<IReadOnlyList<ConnectorServer>> Status(CancellationToken ct) {
			if (++reads == 1) return Task.FromResult<IReadOnlyList<ConnectorServer>>([new("fake", ConnectorState.Connecting, "", "mcp__fake__")]);
			limit.Cancel();
			return Task.FromCanceled<IReadOnlyList<ConnectorServer>>(ct);
		}

		var failure = await Assert.ThrowsAsync<ConnectorException>(
			() => AcpConnectorTurn.ReadyAsync(profile, request, Status, TimeProvider.System, limit.Token, CancellationToken.None));

		Assert.Equal("Connector 'fake' was still connecting after 1 s.", failure.Message);
	}

	[Theory]
	[InlineData("wrong-arguments", "The helper model tried fake: echo with different arguments; Weavie refused it.")]
	[InlineData("wrong-tool", "The helper agent started fake: other, which Weavie did not allow; Weavie cancelled the call.")]
	[InlineData("no-tool", "The helper model did not call the tool: I have no such tool.")]
	[InlineData("tool-error", "echo failed")]
	public async Task AllowsOnlyTheExactCallAndReportsWhatHappenedWithItsUsage(string mode, string detail) {
		State($$"""{"mode":"{{mode}}"}""");

		var failure = Assert.IsType<ConnectorCallFailure>(await Call(Echo, """{"q":1}"""));

		Assert.Equal(detail, failure.Detail);
		Assert.NotNull(failure.Usage);
		Assert.Equal(mode == "tool-error", Log().Contains("permission s1 allow"));
	}

	[Theory]
	[InlineData("needs-auth", "Connector 'fake' needs sign-in in Fake ACP.")]
	[InlineData("failed", "Connector 'fake' failed: token _expired in Fake ACP.")]
	[InlineData("disabled", "Connector 'fake' is disabled in Fake ACP.")]
	public async Task ReportsAConnectorThatCannotServeWithNoTurn(string server, string detail) {
		State($$"""{"server":"{{server}}"}""");

		var failure = Assert.IsType<ConnectorCallFailure>(await Call(Echo, "{}"));

		Assert.Equal(detail, failure.Detail);
		Assert.Null(failure.Usage);
	}

	[Fact]
	public async Task NamesTheConnectedConnectorsWhenNoneServesTheTool() {
		var time = OpenOnManualClock();
		var call = Call("mcp__nope__x", "{}", TimeSpan.FromSeconds(1));
		await PollingAsync(time);

		time.Advance(TimeSpan.FromSeconds(1));

		var failure = Assert.IsType<ConnectorCallFailure>(await Answered(call));
		Assert.Equal("No connector serves 'mcp__nope__x' after 1 s. Connected: fake, other srv.", failure.Detail);
	}

	[Fact]
	public async Task ForksRunInParallelAndEachClosesItsOwn() {
		await Call(Echo, "{}");

		var calls = await Task.WhenAll(Enumerable.Range(0, 3).Select(index => Call(Echo, $$"""{"n":{{index}}}""")));

		Assert.All(calls, call => Assert.IsType<ConnectorCallSuccess>(call));
		await Wait.UntilAsync(() => Log().Count(line => line.StartsWith("close s", StringComparison.Ordinal)) == 3, TimeSpan.FromSeconds(10));
	}

	[Fact]
	public async Task ABaseTurnHoldsTheBaseAlone() {
		var time = OpenOnManualClock();
		State("""{"mode":"hang"}""");
		var hung = Call(Echo, "{}", TimeSpan.FromSeconds(2));
		await LoggedAsync(BasePrompt);
		State("""{"mode":"ok"}""");
		var next = Call(Echo, "{}");

		time.Advance(TimeSpan.FromSeconds(2));

		Assert.True(Assert.IsType<ConnectorCallSuccess>(await Answered(next)).Cold);
		Assert.Equal("The connector call passed its 2 s limit.", Assert.IsType<ConnectorCallFailure>(await Answered(hung)).Detail);
		string[] log = Log();
		Assert.InRange(Array.IndexOf(log, "cancel s1"), 0, Array.LastIndexOf(log, BasePrompt) - 1);
		Assert.DoesNotContain(log, line => line.StartsWith("open s2", StringComparison.Ordinal));
	}

	[Fact]
	public async Task CancellingTheCallerCancelsAndClosesItsFork() {
		await Call(Echo, "{}");
		State("""{"mode":"hang"}""");
		using var stop = new CancellationTokenSource();
		var call = Call(Echo, "{}", TimeSpan.FromSeconds(30), stop.Token);
		await Wait.UntilAsync(() => Log().Any(line => line.StartsWith("prompt s2", StringComparison.Ordinal)), TimeSpan.FromSeconds(10));

		await stop.CancelAsync();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
		await LoggedAsync("close s2");
		string[] log = Log();
		Assert.InRange(Array.IndexOf(log, "cancel s2"), 0, Array.IndexOf(log, "close s2") - 1);
		Assert.False(Helper.Failed);
	}

	[Fact]
	public async Task AnAgentWithNoDialectIsNotSupported() {
		State("""{"agentName":"someone-else"}""");

		var failure = Assert.IsType<ConnectorCallFailure>(await Call(Echo, "{}"));

		Assert.Equal("Connector calls through Fake ACP are not supported: it has no connector status check.", failure.Detail);
		Assert.True(Helper.Failed);
	}

	[Fact]
	public async Task AnExitDuringTheCallFailsTheHelperWithItsErrorOutput() {
		State("""{"mode":"crash"}""");

		var failure = Assert.IsType<ConnectorCallFailure>(await Call(Echo, "{}"));

		Assert.StartsWith("Fake ACP exited during the call.", failure.Detail, StringComparison.Ordinal);
		Assert.Contains("fake connector helper crashed", failure.Detail, StringComparison.Ordinal);
		Assert.True(Helper.Failed);
	}

	[Fact]
	public async Task ListsTheConnectorsWithNoTurn() {
		var servers = await ListConnectors();

		Assert.Equal([
			new ConnectorServer("fake", ConnectorState.Connected, "1 tool", "mcp__fake__"),
			new ConnectorServer("other srv", ConnectorState.Connected, "2 tools", "mcp__other_srv__"),
		], servers);
		Assert.DoesNotContain(Log(), line => line.StartsWith("prompt", StringComparison.Ordinal));
	}

	[Fact]
	public async Task EverySessionOpensWithoutTheUsersSettingsRules() {
		await Call(Echo, "{}");
		await Call(Echo, "{}");

		Assert.Equal(["meta s1 settingSources=[]", "meta s2 settingSources=[]"], Log().Where(line => line.StartsWith("meta", StringComparison.Ordinal)));
	}

	[Fact]
	public async Task AModeThatDoesNotTake_FailsBeforeAnyTurn() {
		State("""{"stickyMode":true}""");

		var failure = Assert.IsType<ConnectorCallFailure>(await Call(Echo, "{}"));

		Assert.StartsWith("Fake ACP reports mode 'bypassPermissions' after Weavie set 'default'", failure.Detail, StringComparison.Ordinal);
		Assert.DoesNotContain(Log(), line => line.StartsWith("prompt", StringComparison.Ordinal));
	}

	[Theory]
	[InlineData("unasked-tool", "ls")]
	[InlineData("preallowed", "fake: echo")]
	public async Task AToolWeavieDidNotAllow_FailsTheCallAndCancelsTheTurn(string mode, string title) {
		await Call(Echo, "{}");
		State($$"""{"mode":"{{mode}}"}""");

		var failure = Assert.IsType<ConnectorCallFailure>(await Call(Echo, """{"q":1}"""));

		Assert.Equal($"The helper agent started {title}, which Weavie did not allow; Weavie cancelled the call.", failure.Detail);
		await LoggedAsync("cancel s2");
	}

	[Fact]
	public async Task TheAgentsToolLookup_NeedsNoApproval() {
		State("""{"mode":"lookup"}""");

		Assert.IsType<ConnectorCallSuccess>(await Call(Echo, "{}"));
	}

	[Fact]
	public async Task APermissionRequestWithNoToolCallId_IsRefused() {
		State("""{"mode":"no-call-id"}""");

		var failure = Assert.IsType<ConnectorCallFailure>(await Call(Echo, "{}"));

		Assert.Equal("Fake ACP asked to run fake: echo with no tool call id; Weavie refused it.", failure.Detail);
		Assert.DoesNotContain("permission s1 allow", Log());
	}

	[Fact]
	public async Task AStalledFork_FailsAtItsDeadline_AndFreesTheBase() {
		await Call(Echo, "{}");
		State("""{"hangFork":true}""");

		var stalled = Assert.IsType<ConnectorCallFailure>(await Call(Echo, "{}", TimeSpan.FromSeconds(2)).WaitAsync(TimeSpan.FromSeconds(10)));

		Assert.Equal("The connector call passed its 2 s limit.", stalled.Detail);
		Assert.Contains("fork held", Log());
		await Helper.ListAsync(TimeSpan.FromSeconds(30), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
	}

	[Fact]
	public async Task AStalledFork_RetiresTheHelper_SoNoLaterOpenQueuesBehindIt() {
		await Call(Echo, "{}");
		State("""{"hangFork":true}""");

		Assert.IsType<ConnectorCallFailure>(await Call(Echo, "{}", TimeSpan.FromSeconds(2)).WaitAsync(TimeSpan.FromSeconds(10)));

		Assert.True(Helper.Failed);
	}

	[Fact]
	public async Task ATurnPastItsDeadline_RejectsAMatchingRequestThatArrivesWhileItDrains() {
		var time = OpenOnManualClock();
		State("""{"mode":"late-permission"}""");
		var call = Call(Echo, "{}", TimeSpan.FromSeconds(1));
		await LoggedAsync(BasePrompt);

		time.Advance(TimeSpan.FromSeconds(1));

		var failure = Assert.IsType<ConnectorCallFailure>(await Answered(call));
		Assert.Equal("The connector call passed its 1 s limit.", failure.Detail);
		await LoggedAsync("permission s1 reject");
		Assert.DoesNotContain("permission s1 allow", Log());
	}

	[Fact]
	public async Task ARefusalInTheTurn_FailsTheCallEvenWhenTheAllowedCallSucceeded() {
		State("""{"mode":"extra-request"}""");

		var failure = Assert.IsType<ConnectorCallFailure>(await Call(Echo, """{"q":1}"""));

		Assert.Equal("The helper model tried fake: echo with different arguments; Weavie refused it.", failure.Detail);
	}

	[Fact]
	public async Task ARequestAfterTheResult_IsRefusedAndFailsTheCall() {
		State("""{"mode":"after-result"}""");

		var failure = Assert.IsType<ConnectorCallFailure>(await Call(Echo, "{}"));

		Assert.Equal("Fake ACP asked to run fake: echo once the call was over; Weavie refused it.", failure.Detail);
		Assert.Equal(["permission s1 allow", "permission s1 reject"], Log().Where(line => line.StartsWith("permission", StringComparison.Ordinal)));
	}

	[Fact]
	public void TheDeadline_ClosesAdmissionBeforeAnyOfItsCallbacksRun() {
		using var limit = new CancellationTokenSource();
		using var arguments = JsonDocument.Parse("{}");
		// The session is reached only by a running prompt, and this turn never runs one.
		var turn = new AcpConnectorTurn(null!,
			new AcpConnectorProfile("fake-acp", "Fake ACP", Profile, ClaudeConnectorDialect.Instance),
			new ConnectorCallRequest(Echo, arguments.RootElement.Clone(), TimeSpan.FromSeconds(30)), inBase: false, limit.Token);
		using var request = JsonDocument.Parse("""
			{"toolCall":{"toolCallId":"call-1","rawInput":{},"_meta":{"claudeCode":{"toolName":"mcp__fake__echo"}}},
			 "options":[{"optionId":"allow","kind":"allow_once"},{"optionId":"reject","kind":"reject_once"}]}
			""");

		// Callbacks run newest first, so this one answers the request before any the turn could have registered.
		string? answer = null;
		limit.Token.Register(() => answer = turn.OnPermission(request.RootElement)["outcome"]?["optionId"]?.GetValue<string>());

		limit.Cancel();

		Assert.Equal("reject", answer);
	}

	[Fact]
	public async Task CancellingTheCallerDuringAnUnansweredForkOpen_RetiresTheHelper() {
		await Call(Echo, "{}");
		State("""{"hangFork":true}""");
		using var stop = new CancellationTokenSource();
		var call = Call(Echo, "{}", TimeSpan.FromSeconds(30), stop.Token);
		await LoggedAsync("fork held");

		await stop.CancelAsync();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call).WaitAsync(TimeSpan.FromSeconds(10));
		Assert.True(Helper.Failed);
	}

	[Fact]
	public async Task AToolLookupWithNoToolCallId_IsNotExempt() {
		State("""{"mode":"lookup-no-id"}""");

		var failure = Assert.IsType<ConnectorCallFailure>(await Call(Echo, "{}"));

		Assert.Equal("The helper agent started Search tools, which Weavie did not allow; Weavie cancelled the call.", failure.Detail);
	}

	[Fact]
	public async Task AnIdOfAClosedSession_IsNeverBoundAgain() {
		await Call(Echo, "{}");
		Assert.IsType<ConnectorCallSuccess>(await Call(Echo, "{}"));
		await LoggedAsync("close s2");
		State("""{"reuseForkId":true}""");

		Assert.IsType<ConnectorCallFailure>(await Call(Echo, "{}", TimeSpan.FromSeconds(5)));
	}

	[Fact]
	public async Task AConnectorThatNeverComes_LeavesTheBaseFreeBetweenStatusReads() {
		var time = OpenOnManualClock();
		await Answered(Call(Echo, "{}"));
		var waiting = Call("mcp__nope__x", "{}", TimeSpan.FromSeconds(3));
		await PollingAsync(time);

		Assert.IsType<ConnectorCallSuccess>(await Answered(Call(Echo, """{"q":2}""")));
		time.Advance(TimeSpan.FromSeconds(3));
		Assert.IsType<ConnectorCallFailure>(await Answered(waiting));
	}

	[Fact]
	public async Task ACancelledBaseTurn_HoldsTheBaseUntilTheAgentHasEndedIt() {
		var time = OpenOnManualClock();
		State("""{"mode":"slow-cancel"}""");
		var cancelled = Call(Echo, "{}", TimeSpan.FromSeconds(1));
		await LoggedAsync(BasePrompt);
		time.Advance(TimeSpan.FromSeconds(1));
		await LoggedAsync("cancel s1");
		State("""{"mode":"no-tool"}""");

		var next = Assert.IsType<ConnectorCallFailure>(await Answered(Call(Echo, "{}")));

		Assert.Equal("The helper model did not call the tool: I have no such tool.", next.Detail);
		Assert.Equal("The connector call passed its 1 s limit.", Assert.IsType<ConnectorCallFailure>(await Answered(cancelled)).Detail);
		string[] log = Log();
		Assert.InRange(Array.IndexOf(log, "end s1 cancelled"), 0, Array.LastIndexOf(log, BasePrompt) - 1);
	}

	[Fact]
	public async Task ListingTheConnectors_FailsAtItsDeadlineWhileTheBaseIsHeld() {
		State("""{"mode":"hang"}""");
		var held = Call(Echo, "{}", TimeSpan.FromSeconds(30));
		await LoggedAsync(BasePrompt);

		var refused = await Assert.ThrowsAsync<ConnectorException>(() => Helper.ListAsync(TimeSpan.FromSeconds(1), CancellationToken.None))
			.WaitAsync(TimeSpan.FromSeconds(10));

		Assert.Equal("Listing the connectors passed its 1 s limit.", refused.Message);
		Assert.False(held.IsCompleted);
	}

	// Flaked 2026-12-13 03:24 UTC (https://github.com/Kapps/weavie/actions/runs/49061018242/job/150912363440): the limit fired
	// during the helper's start.
	[Fact]
	public async Task ABaseTurnTheAgentNeverEnds_RetiresTheHelperWhenItsCallGivesUp() {
		var time = OpenOnManualClock();
		State("""{"mode":"deaf-cancel"}""");
		var call = Call(Echo, "{}", TimeSpan.FromSeconds(1));
		await LoggedAsync(BasePrompt);

		time.Advance(TimeSpan.FromSeconds(1));

		var failure = Assert.IsType<ConnectorCallFailure>(await Answered(call));
		Assert.Equal("The connector call passed its 1 s limit.", failure.Detail);
		await LoggedAsync("cancel s1");
		Assert.True(Helper.Failed);
	}

	[Fact]
	public async Task AClosedForkLeavesNoEndpointBehind() {
		await Call(Echo, "{}");

		await Task.WhenAll(Enumerable.Range(0, 3).Select(index => Call(Echo, $$"""{"n":{{index}}}""")));

		var helper = (AcpConnectorHelper)Helper;
		await Wait.UntilAsync(() => helper.EndpointCount == 1, TimeSpan.FromSeconds(10));
	}

	[Fact]
	public async Task AHelperThatCannotLaunch_FailsInsteadOfHanging() {
		await using var helper = new AcpAgentProvider(
			new AcpAgentDefinition {
				Id = "fake",
				Name = "Missing ACP",
				Command = Path.Combine(_root.Path, "no-such-agent"),
				Arguments = [],
				Environment = new Dictionary<string, string>(StringComparer.Ordinal),
			},
			new AcpSessionStore(Path.Combine(_root.Path, "missing.db")),
			TestAgentDefaults.At(_root.Path),
			_ => { }).OpenConnectorHelper(Profile, Path.Combine(_root.Path, "missing"), TimeProvider.System);

		var refused = await Assert.ThrowsAsync<ConnectorException>(() => helper.ListAsync(TimeSpan.FromSeconds(30), CancellationToken.None)).WaitAsync(TimeSpan.FromSeconds(10));

		Assert.StartsWith("Missing ACP could not start the connector helper", refused.Message, StringComparison.Ordinal);
		Assert.True(helper.Failed);
	}

	[Fact]
	public async Task ACallThatTimesOutWhileTheHelperStarts_LeavesItWithNoCacheLifetime() {
		State("""{"slowInitialize":true}""");

		var failure = Assert.IsType<ConnectorCallFailure>(await Call(Echo, "{}", TimeSpan.FromSeconds(1)));

		Assert.Equal("The connector call passed its 1 s limit.", failure.Detail);
		Assert.Null(Helper.CacheLifetime);
	}

	// Opens the helper on a clock only the test moves, so a deadline lands where the test puts it, never mid-start under load.
	private ManualTimeProvider OpenOnManualClock() {
		Assert.Null(_helper);
		var time = new ManualTimeProvider();
		_helper = Open(time);
		return time;
	}

	private IConnectorHelper Open(TimeProvider time) => Provider("Fake ACP").OpenConnectorHelper(Profile, Path.Combine(_root.Path, "helper"), time);

	// A lone call on the manual clock is parked in its readiness poll once its deadline and its poll delay both wait on it.
	private static Task PollingAsync(ManualTimeProvider time) => Wait.UntilAsync(() => time.Scheduled == 2, TimeSpan.FromSeconds(10));

	// A call on the manual clock has no deadline the test hasn't advanced, so it is bounded here to fail rather than hang.
	private static Task<ConnectorCallOutcome> Answered(Task<ConnectorCallOutcome> call) => call.WaitAsync(TimeSpan.FromSeconds(10));

	private Task<IReadOnlyList<ConnectorServer>> ListConnectors() => Helper.ListAsync(TimeSpan.FromSeconds(30), CancellationToken.None);

	private Task<ConnectorCallOutcome> Call(string tool, string arguments) => Call(tool, arguments, TimeSpan.FromSeconds(30));

	private Task<ConnectorCallOutcome> Call(string tool, string arguments, TimeSpan limit) =>
		Call(tool, arguments, limit, CancellationToken.None);

	private Task<ConnectorCallOutcome> Call(string tool, string arguments, TimeSpan limit, CancellationToken ct) {
		using var document = JsonDocument.Parse(arguments);
		return Helper.CallAsync(new ConnectorCallRequest(tool, document.RootElement.Clone(), limit), ct);
	}

	private void State(string json) => File.WriteAllText(StateFile, json);

	// A fork's cancel and close go out as its call returns, without the call waiting for them.
	private Task LoggedAsync(string line) => Wait.UntilAsync(() => Log().Contains(line), TimeSpan.FromSeconds(10));

	private string[] Log() {
		string path = Path.Combine(_root.Path, "connector.log");
		return File.Exists(path) ? File.ReadAllLines(path) : [];
	}

	private AcpAgentProvider Provider(string name) => new(
		new AcpAgentDefinition {
			Id = "fake",
			Name = name,
			Command = AcpAgentSessionFixture.ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
			Arguments = ["connector", StateFile],
			Environment = new Dictionary<string, string>(StringComparer.Ordinal),
		},
		new AcpSessionStore(Path.Combine(_root.Path, "sessions.db")),
		TestAgentDefaults.At(_root.Path),
		_ => { });
}
