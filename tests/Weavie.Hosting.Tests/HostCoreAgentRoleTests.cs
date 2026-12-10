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
		await one.SaveRoleAsync("mine", false);
		await Assert.ThrowsAsync<AgentControlException>(() => one.SaveRoleAsync("mine", false));
		await one.SaveRoleAsync("mine", true);
		await one.MakeDefaultAsync();
		var three = await NewSessionAsync(host, "three", null);

		Assert.Equal("mine", host.AgentDefaults.DefaultRole(Provider));
		Assert.Equal(("GPT Next", "GPT Test", "GPT Next"), (Model(one), Model(two), Model(three)));
		Assert.Equal(("mine", "mine"), (one.AgentControls.Saved!.Role, three.AgentControls.Saved!.Role));
		await Eventually(() => Roles(host, two).GetProperty("defaultRole").GetString() == "mine");
	}

	[Fact]
	public async Task MakeDefaultMovesTheStarAndRefusesASessionThatIsNoRoleOrDiffersFromIt() {
		var (host, one) = await StartAsync();
		await using var _ = host;
		await SaveRoleAsync(host, "cheap", "GPT Next");

		var roleless = await Assert.ThrowsAsync<AgentControlException>(one.MakeDefaultAsync);
		await one.ApplyRoleAsync("cheap");
		await one.MakeDefaultAsync();
		await one.SetAgentControlAsync("model", "GPT Test");
		var edited = await Assert.ThrowsAsync<AgentControlException>(one.MakeDefaultAsync);
		var two = await NewSessionAsync(host, "two", null);

		Assert.Contains("on no role", roleless.Message, StringComparison.Ordinal);
		Assert.Contains("differs from cheap", edited.Message, StringComparison.Ordinal);
		Assert.Equal("cheap", host.AgentDefaults.DefaultRole(Provider));
		Assert.Equal(("GPT Next", "cheap"), (Model(two), two.AgentControls.Saved!.Role));
		await Eventually(() => Roles(host, one).GetProperty("noDefault").GetString()?.Contains("differs from cheap", StringComparison.Ordinal) == true);
	}

	[Fact]
	public async Task ARoleReturnsWhatItDoesntSetToWhatTheAgentOpenedOnWhenNothingIsSaved() {
		var (host, session) = await StartAsync();
		await using var _ = host;
		await SaveRoleAsync(host, "cheap", "GPT Next");
		await session.SetAgentControlAsync("sandbox", "Read only");

		await session.ApplyRoleAsync("cheap");

		var axes = session.Agent.Controls!.ControlState.Axes;
		Assert.Equal(("GPT Next", "Workspace write"), (Model(session), axes.Single(a => a.Id == "sandbox").Value));
		await Eventually(() => !Roles(host, session).GetProperty("edited").GetBoolean());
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
