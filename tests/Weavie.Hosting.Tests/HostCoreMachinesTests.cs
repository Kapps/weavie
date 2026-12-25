using System.Text.Json;
using Weavie.Core.Shell;
using Weavie.Core.Workspaces;
using Weavie.TestSupport;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>How a window finds, opens and clones its own workspace on the machines the user added.</summary>
public sealed class HostCoreMachinesTests : IAsyncLifetime {
	private const string Origin = "https://github.com/example/game.git";
	private FakeRunner _devbox = null!;
	private TestHost _host = null!;

	public async Task InitializeAsync() {
		_devbox = await FakeRunner.StartAsync();
		_host = await TestHost.StartAsync(repo => TempGitRepo.Run(repo, "remote", "add", "origin", $"https://user:secret@{Origin["https://".Length..]}"));
	}

	public async Task DisposeAsync() {
		await _host.DisposeAsync();
		await _devbox.DisposeAsync();
	}

	[Fact]
	public async Task AMachineIsAddedOnlyWhenItsRunnerAcceptsTheToken() {
		var refused = await Assert.ThrowsAnyAsync<Exception>(() => AddAsync("wrong"));
		await AddAsync(_devbox.Agent.Token);

		Assert.Contains("devbox doesn't accept this token.", refused.Message, StringComparison.Ordinal);
		var pushed = Assert.Single(_host.Bridge.PostedEvents("remoteAgents", "changed"));
		var agent = Assert.Single(pushed.GetProperty("agents").EnumerateArray());
		Assert.Equal("""{"name":"devbox"}""", agent.GetRawText());
	}

	[Fact]
	public async Task TheWindowsRepoIsFoundOnAMachineByItsOrigin() {
		await AddAsync(_devbox.Agent.Token);
		_devbox.Folders["/src/infra"] = "https://github.com/example/infra";

		var before = await ConnectAsync();
		_devbox.Folders["/src/game"] = "git@github.com:example/game.git";
		var after = await ConnectAsync();

		Assert.Equal((null, true), before);
		Assert.Equal((_devbox.AddressOf("/src/game"), true), after);
		Assert.All(_devbox.Calls, call => Assert.Equal($"find {Origin}", call));
	}

	[Fact]
	public async Task ReconnectingStaysOnTheSameCheckoutWhileItIsThere() {
		await AddAsync(_devbox.Agent.Token);
		_devbox.Folders["/src/game"] = Origin;
		_devbox.Folders["/src/game-2"] = Origin;
		var (Address, _) = await ConnectAsync();
		var again = await ConnectAsync("/src/game");
		_devbox.Folders.Remove("/src/game");
		var moved = await ConnectAsync("/src/game");

		Assert.Equal(_devbox.AddressOf("/src/game-2"), Address);
		Assert.Equal(_devbox.AddressOf("/src/game"), again.Address);
		Assert.Equal(_devbox.AddressOf("/src/game-2"), moved.Address);
	}

	[Fact]
	public async Task AFolderWithNoOriginCantBeRecognisedElsewhere() {
		using var notes = new TempDirectory("weavie-notes");
		await AddAsync(_devbox.Agent.Token);

		await _host.OpenAsync(new Workspace.Local(notes.Path));

		Assert.Equal((null, false), await ConnectAsync());
		Assert.Empty(_devbox.Calls);
	}

	[Fact]
	public async Task CloneHereSendsTheOriginWithoutItsPasswordAndReportsWhatGitSaid() {
		await AddAsync(_devbox.Agent.Token);
		_devbox.CloneProblem = "fatal: could not read from remote repository.";
		var refused = await Assert.ThrowsAnyAsync<Exception>(CloneAsync);
		_devbox.CloneProblem = null;

		var cloned = await CloneAsync();

		Assert.Contains("fatal: could not read from remote repository.", refused.Message, StringComparison.Ordinal);
		Assert.Equal("/src/game", cloned.GetProperty("folder").GetString());
		Assert.All(_devbox.Calls, call => Assert.Equal($"clone {Origin} /src", call));
		Assert.Equal(_devbox.AddressOf("/src/game"), (await ConnectAsync()).Address);
	}

	[Fact]
	public async Task OnlyTheFirstVisitToAMachineLooksForTheRepo() {
		await AddAsync(_devbox.Agent.Token);

		await _host.HostRequestAsync<JsonElement>("machines", "folders", new { machine = "devbox", path = (string?)null, match = true });
		await _host.HostRequestAsync<JsonElement>("machines", "folders", new { machine = "devbox", path = "/srv", match = false });

		Assert.Equal([$"folders - {Origin}", "folders /srv -"], _devbox.Calls);
	}

	[Fact]
	public async Task AFolderOpenedOnAMachineGetsAWindowOfItsOwn() {
		await AddAsync(_devbox.Agent.Token);
		_devbox.Folders["/srv/api"] = "https://github.com/example/api";
		var menu = new OpenedWorkspaces();
		await _host.OpenAsync(_host.Core.Workspace, platform => platform.MenuActions = menu);

		await _host.HostRequestAsync<JsonElement>("machines", "openWindow", new { machine = "devbox", folder = "/srv/api" });

		await Wait.UntilAsync(() => menu.Opened.Count == 1);
		Assert.Equal([new Workspace.Remote("devbox", "/srv/api", "https://github.com/example/api")], menu.Opened);
	}

	[Fact]
	public async Task AWindowWithNoLocalCopyRunsNothingHere() {
		await AddAsync(_devbox.Agent.Token);
		var api = new Workspace.Remote("devbox", "/srv/api", "https://github.com/example/api");

		await _host.OpenAsync(api);
		var hello = await _host.HostRequestAsync<JsonElement>("connection", "hello", new { });

		Assert.Empty(hello.GetProperty("sessions").EnumerateArray());
		Assert.Equal("""{"machine":"devbox","switches":false}""", hello.GetProperty("home").GetProperty("workspace").GetRawText());
		Assert.Equal((_devbox.AddressOf("/srv/api"), true), await ConnectAsync());
		Assert.Equal(["open /srv/api"], _devbox.Calls);
	}

	[Fact]
	public void AWindowShowsEveryMachinesCopyOfItsRepoAndNoOtherFolder() {
		var core = _host.Core;

		Assert.True(core.Shows(new Workspace.Local(_host.RepoRoot)));
		Assert.True(core.Shows(new Workspace.Remote("devbox", "/src/game", "git@github.com:example/game.git")));
		Assert.False(core.Shows(new Workspace.Remote("devbox", "/src/infra", "https://github.com/example/infra")));
		Assert.False(core.Shows(new Workspace.Remote("devbox", "/src/game", null)));
		Assert.False(core.Shows(new Workspace.Local(Path.GetTempPath())));
	}

	private Task AddAsync(string token) =>
		_host.HostRequestAsync<JsonElement>("remoteAgents", "add", new { name = "devbox", url = _devbox.Agent.Url, token });

	private Task<JsonElement> CloneAsync() =>
		_host.HostRequestAsync<JsonElement>("machines", "clone", new { machine = "devbox", parent = "/src" });

	private Task<(string? Address, bool Recognisable)> ConnectAsync() => ConnectAsync(null);

	private async Task<(string? Address, bool Recognisable)> ConnectAsync(string? connected) {
		var answer = await _host.HostRequestAsync<JsonElement>("machines", "connect", new { machine = "devbox", connected });
		return (answer.GetProperty("address").GetString(), answer.GetProperty("recognisable").GetBoolean());
	}

	private sealed class OpenedWorkspaces : IShellMenuActions {
		public List<Workspace> Opened { get; } = [];

		public void OpenWorkspace(Workspace workspace) => Opened.Add(workspace);
		public void CloseWindow() { }
		public void Quit() { }
		public void ShowOpenFolderPicker() { }
	}
}
