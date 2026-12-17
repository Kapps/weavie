using System.Text.Json;
using Weavie.Core.Agents;
using Weavie.Core.Commands;
using Weavie.Core.Configuration;
using Weavie.Core.Sessions;
using Xunit;
using static Weavie.Hosting.Tests.HostCoreWorkflowTests;

namespace Weavie.Hosting.Tests;

// A session's role through HostCore: a pick stays in its session, a role applies and resets, saving and making a
// default reach the next session and no other, and a workflow stage's role shows and locks while it holds.
public sealed class HostCoreAgentRoleTests {
	private const string Provider = "structured";

	private static async Task<(TestHost Host, HostSession Session)> StartAsync() {
		var host = await HostCoreWorkflowTests.StartAsync(new DecisionStub("yes", 0.9), CommitFlow);
		return (host, await NewSessionAsync(host, "one", null));
	}

	private static async Task<HostSession> NewSessionAsync(TestHost host, string branch, string? role) {
		Assert.True((await host.CreateSessionAsync(new NewSessionRequest { Branch = branch, Base = "main", AgentProviderId = Provider, Role = role })).Ok);
		var session = host.Session(branch);
		await Eventually(() => session.AgentControls.Saved is not null);
		return session;
	}

	private static async Task SaveRoleAsync(TestHost host, string role, string model) => Assert.True((await host.InvokeCommandAsync(
		"one", CoreCommands.WorkflowSetRole, new { role, provider = Provider, agent = new { provider = Provider, model } }, CancellationToken.None)).Ok);

	private static HostSession.AgentControlReview Review(TestHost host, HostSession session, string? link) =>
		new(host.WorkflowRoles.Snapshot(Provider).Revision, link, session.Agent.Controls!.ControlState.Axes.ToDictionary(axis => axis.Id, axis => axis.Value));

	private static string Model(HostSession session) => session.Agent.Controls!.ControlState.Axes.Single(a => a.Id == "model").Value;

	private static JsonElement Roles(TestHost host, HostSession session) =>
		host.Bridge.PostedEvents(session.Address, "agent", "controls").Last().GetProperty("state").GetProperty("roles");

	private static string[] Changed(JsonElement roles) => [.. roles.GetProperty("changed").EnumerateArray().Select(axis => axis.GetString()!)];

	[Fact]
	public async Task APickStaysInItsSessionAndSessionsStartedAfterItKeepTheDefault() {
		var (host, one) = await StartAsync();
		await using var _ = host;
		var two = await NewSessionAsync(host, "two", null);

		await one.SetAgentControlAsync("model", "GPT Next");
		var three = await NewSessionAsync(host, "three", null);

		Assert.Equal(("GPT Next", "GPT Test", "GPT Test"), (Model(one), Model(two), Model(three)));
		await Eventually(() => Roles(host, one).GetProperty("edited").GetBoolean());
		Assert.Equal(["model"], Changed(Roles(host, one)));
		Assert.Empty(Changed(Roles(host, two)));
	}

	[Fact]
	public async Task ARoleAppliesToThisSessionAndResetUndoesAnEditToIt() {
		var (host, session) = await StartAsync();
		await using var _ = host;
		await SaveRoleAsync(host, "cheap", "GPT Next");

		await session.ApplyRoleAsync("cheap");
		await Eventually(() => Roles(host, session).GetProperty("role").GetString() == "cheap");
		Assert.Equal(("GPT Next", false), (Model(session), Roles(host, session).GetProperty("edited").GetBoolean()));
		Assert.Contains(Roles(host, session).GetProperty("available").EnumerateArray(), role =>
			role.GetProperty("name").GetString() == "cheap" && role.GetProperty("summary").GetString() == "GPT Next");

		await session.SetAgentControlAsync("model", "GPT Test");
		await Eventually(() => Roles(host, session).GetProperty("edited").GetBoolean());
		await session.ResetToRoleAsync();

		await Eventually(() => !Roles(host, session).GetProperty("edited").GetBoolean());
		Assert.Equal(("GPT Next", "cheap"), (Model(session), session.AgentControls.Saved!.Role));
	}

	[Fact]
	public async Task ARoleTheAgentNoLongerOffersLeavesTheSessionAsItWas() {
		var (host, session) = await StartAsync();
		await using var _ = host;
		await SaveRoleAsync(host, "gone", "GPT Gone");

		var error = await Assert.ThrowsAsync<AgentControlException>(() => session.ApplyRoleAsync("gone"));

		Assert.Contains("GPT Gone", error.Message, StringComparison.Ordinal);
		Assert.Equal(("GPT Test", null), (Model(session), session.AgentControls.Saved!.Role));
		await Assert.ThrowsAsync<AgentControlException>(() => session.ApplyRoleAsync("never-saved"));
	}

	[Fact]
	public async Task SavingARoleAndMakingItTheDefaultStartsNewSessionsOnItAndLeavesOpenOnesAlone() {
		var (host, one) = await StartAsync();
		await using var _ = host;
		var two = await NewSessionAsync(host, "two", null);

		await one.SetAgentControlAsync("model", "GPT Next");
		await one.SaveRoleAsync(new("mine", false, Review(host, one, null)));
		await Assert.ThrowsAsync<AgentControlException>(() => one.SaveRoleAsync(new("mine", false, Review(host, one, "mine"))));
		await one.SaveRoleAsync(new("mine", true, Review(host, one, "mine")));
		await one.MakeDefaultAsync(Review(host, one, "mine"));
		var three = await NewSessionAsync(host, "three", null);

		Assert.Equal("mine", host.AgentDefaults.DefaultRole(Provider));
		Assert.Equal(("GPT Next", "GPT Test", "GPT Next"), (Model(one), Model(two), Model(three)));
		Assert.Equal(("mine", "mine"), (one.AgentControls.Saved!.Role, three.AgentControls.Saved!.Role));
		await Eventually(() => Roles(host, two).GetProperty("defaultRole").GetString() == "mine");
	}

	[Fact]
	public async Task EditedDefaultsLeaveTheRoleAndSessionAloneAndPermissionChangesAreSeparate() {
		var (host, one) = await StartAsync();
		await using var _ = host;
		await SaveRoleAsync(host, "cheap", "GPT Test");
		await one.ApplyRoleAsync("cheap");
		await one.MakeDefaultAsync(Review(host, one, "cheap"));
		var beforePick = Review(host, one, "cheap");
		await one.SetAgentControlAsync("model", "GPT Next");
		await one.SetAgentControlAsync("sandbox", "Read only");
		await Assert.ThrowsAsync<AgentControlException>(() => one.MakeDefaultAsync(beforePick));
		Assert.Equal("cheap", host.AgentDefaults.DefaultRole(Provider));
		await one.MakeDefaultAsync(Review(host, one, null));

		var two = await NewSessionAsync(host, "two", null);
		Assert.Equal(("GPT Next", null), (Model(two), two.AgentControls.Saved!.Role));
		Assert.Equal("Workspace write", two.AgentControls.Saved.Values["sandbox"]);
		Assert.Equal("cheap", one.AgentControls.Saved!.Role);
		Assert.Null(host.AgentDefaults.DefaultRole(Provider));
		Assert.Equal("GPT Test", host.WorkflowRoles.Find(Provider, "cheap")!.Model);
		var listing = await host.HostRequestAsync<JsonElement>("sessionCreation", "roles", new { providerId = Provider });
		Assert.Equal("GPT Next", listing.GetProperty("setup").GetString());
		await one.SetDefaultPermissionsAsync(Review(host, one, null));
		var three = await NewSessionAsync(host, "three", null);
		Assert.Equal(("GPT Next", "Read only"), (Model(three), three.AgentControls.Saved!.Values["sandbox"]));
		Assert.Equal("Workspace write", two.AgentControls.Saved.Values["sandbox"]);
		await one.ResetToRoleAsync();
		Assert.Equal("Read only", one.Agent.Controls!.ControlState.Axes.Single(axis => axis.Id == "sandbox").Value);
		Assert.Equal("GPT Test", Model(one));
		await one.ApplySetupAsync();
		Assert.Equal(("GPT Next", null), (Model(one), one.AgentControls.Saved.Role));
	}

	[Fact]
	public async Task AReplacedRoleRequiresReviewAndAnIndependentDefaultDoesNotFollowLaterReplacements() {
		var (host, one) = await StartAsync();
		await using var _ = host;
		await one.MakeDefaultAsync(Review(host, one, null));
		await SaveRoleAsync(host, "cheap", "GPT Next");
		await one.ApplyRoleAsync("cheap");
		var stale = Review(host, one, "cheap");
		await SaveRoleAsync(host, "cheap", "GPT Test");
		await Assert.ThrowsAsync<AgentControlException>(() => one.MakeDefaultAsync(stale));
		Assert.Equal("GPT Test", host.AgentDefaults.Resolve(Provider).Model);
		await Eventually(() => Roles(host, one).GetProperty("defaults").GetProperty("link").ValueKind == JsonValueKind.Null);
		await one.MakeDefaultAsync(Review(host, one, null));
		await SaveRoleAsync(host, "cheap", "GPT Gone");
		Assert.Equal("GPT Next", host.AgentDefaults.Resolve(Provider).Model);
		Assert.Null(host.AgentDefaults.DefaultRole(Provider));
	}

	[Fact]
	public async Task AnUnavailableDefaultOptionExplainsTheFailedPresetAndRestoresTheSession() {
		var (host, session) = await StartAsync();
		await using var _ = host;
		var setup = new AgentModelSetup("GPT Next", new Dictionary<string, string> { ["gone"] = "high" }, "GPT Next · High");
		var snapshot = host.WorkflowRoles.Snapshot(Provider);
		host.WorkflowRoles.SetStart(Provider, snapshot.Revision, null, snapshot.Start with { Setup = setup });
		var error = await Assert.ThrowsAsync<AgentControlException>(session.ApplySetupAsync);
		Assert.Contains("saved preset sets option \"gone\"", error.Message, StringComparison.Ordinal);
		Assert.Equal("GPT Test", Model(session));
	}

	[Fact]
	public async Task ApplyingAndResettingARoleLeaveTheSessionsAccessAlone() {
		var (host, session) = await StartAsync();
		await using var _ = host;
		await SaveRoleAsync(host, "cheap", "GPT Next");
		await session.SetAgentControlAsync("sandbox", "Read only");

		await session.ApplyRoleAsync("cheap");

		Assert.Equal(("GPT Next", "Read only"), (Model(session), Sandbox()));
		Assert.Equal("Workspace write", session.AgentControls.Saved!.Stock["sandbox"]);
		await session.SetAgentControlAsync("model", "GPT Test");
		await session.ResetToRoleAsync();
		Assert.Equal(("GPT Next", "Read only"), (Model(session), Sandbox()));
		Assert.Equal("Read only", session.AgentControls.Saved.Values["sandbox"]);
		await Eventually(() => !Roles(host, session).GetProperty("edited").GetBoolean());

		string Sandbox() => session.Agent.Controls!.ControlState.Axes.Single(axis => axis.Id == "sandbox").Value;
	}

	[Fact]
	public async Task AForkStartsOnItsSourcesOwnValues() {
		var (host, source) = await StartAsync();
		await using var _ = host;
		await SaveRoleAsync(host, "cheap", "GPT Next");
		await source.ApplyRoleAsync("cheap");
		await source.SetAgentControlAsync("model", "GPT Test");

		Assert.True((await host.InvokeCommandAsync("one", SessionCommands.ForkSession, new { branch = "forked", handoff = "carry on" }, CancellationToken.None)).Ok);
		var fork = host.Session("forked");
		await Eventually(() => fork.AgentControls.Saved is not null);

		Assert.Equal(("GPT Test", "cheap"), (Model(fork), fork.AgentControls.Saved!.Role));
	}

	[Fact]
	public async Task ASessionStartsOnTheRoleItIsAskedForAndAnUnknownOneRefusesBeforeAWorktreeExists() {
		var (host, _) = await StartAsync();
		await using var __ = host;
		await SaveRoleAsync(host, "cheap", "GPT Next");

		var cheap = await NewSessionAsync(host, "cheap-work", "cheap");
		var refused = await host.CreateSessionAsync(new NewSessionRequest { Branch = "nope", Base = "main", AgentProviderId = Provider, Role = "missing" });

		Assert.Equal(("GPT Next", "cheap"), (Model(cheap), cheap.AgentControls.Saved!.Role));
		Assert.False(refused.Ok);
		Assert.Contains("No role \"missing\" runs on structured; it has cheap.", refused.Error, StringComparison.Ordinal);
		Assert.DoesNotContain("nope", host.SessionLabels);
	}

	[Fact]
	public async Task ASessionStartsOnAModelWithNoRoleAndTheComposerListsTheModelsAndWhatAStartOpensOn() {
		var (host, one) = await StartAsync();
		await using var __ = host;
		var provider = Assert.IsType<FakeStructuredAgentProvider>(host.AgentProviders.RequireAvailable(Provider));
		provider.Probed = one.Agent.Controls!.ControlState.Axes;
		host.AgentModels.Start();
		await Eventually(() => host.AgentModels.Find(Provider) is { Status: AgentModelStatus.Ready, Opening: not null });

		Assert.True((await host.CreateSessionAsync(new NewSessionRequest { Branch = "next", Base = "main", AgentProviderId = Provider, Model = "GPT Next" })).Ok);
		var next = host.Session("next");
		await Eventually(() => next.AgentControls.Saved is not null);
		var unknown = await host.CreateSessionAsync(new NewSessionRequest { Branch = "nope", Base = "main", AgentProviderId = Provider, Model = "GPT Nine" });
		var both = await host.CreateSessionAsync(new NewSessionRequest { Branch = "nope", Base = "main", AgentProviderId = Provider, Model = "GPT Next", Role = "cheap" });
		var listing = await host.HostRequestAsync<JsonElement>("sessionCreation", "roles", new { providerId = Provider });

		Assert.Equal(("GPT Next", null), (Model(next), next.AgentControls.Saved!.Role));
		Assert.Equal("structured offers no model \"GPT Nine\"; it has GPT Test, GPT Next, GPT Gone.", unknown.Error);
		Assert.Equal("Pass 'role' or 'model', not both.", both.Error);
		Assert.DoesNotContain("nope", host.SessionLabels);
		Assert.Equal(["GPT Test", "GPT Next", "GPT Gone"], listing.GetProperty("models").EnumerateArray().Select(model => model.GetProperty("id").GetString()));
		Assert.Equal(("GPT Test", JsonValueKind.Null), (listing.GetProperty("opening").GetString(), listing.GetProperty("error").ValueKind));
	}
}
