using System.Diagnostics;
using System.Net;
using Weavie.Core.Remote;
using Weavie.Hosting.Machines;
using Xunit;

namespace Weavie.Remote.Tests;

/// <summary>Several workspaces on one machine, through a real runner and its real workers.</summary>
public sealed class RunnerWorkspaceTests : IAsyncLifetime {
	private const string Origin = "https://github.com/example/game.git";
	private readonly TempDirectory _machine = new("weavie-machine");
	private readonly int _port = Hosts.FreePort();
	// Its own, so finding it in a process's arguments means this runner put it there.
	private readonly string _token = Guid.NewGuid().ToString("N");
	private HostHandle _host = null!;

	private RunnerClient Runner => new(new RemoteAgent("devbox", _host.BaseUrl, _token));

	public async Task InitializeAsync() => _host = await StartAsync();

	public async Task DisposeAsync() {
		await _host.DisposeAsync();
		_machine.Dispose();
	}

	[Fact]
	public async Task Each_folder_is_a_workspace_of_its_own_under_one_address() {
		string game = Repo("game", Origin);
		string infra = Repo("infra", null);

		var first = await Runner.OpenAsync(game, CancellationToken.None);
		Assert.Equal([game], await SessionReposAsync(first));
		var second = await Runner.OpenAsync(infra, CancellationToken.None);
		Assert.Equal([infra], await SessionReposAsync(second));

		Assert.Equal((game, Origin), (first.Folder, first.Origin));
		Assert.NotEqual(first.Path, second.Path);
		Assert.Equal([infra, game], (await Runner.WorkspacesAsync(CancellationToken.None)).Select(workspace => workspace.Folder));
	}

	[Fact]
	public async Task A_repo_is_found_by_its_origin_only_once_its_folder_was_opened() {
		string game = Repo("game", "git@github.com:example/game.git");

		Assert.Null(await Runner.FindRepoAsync(Origin, CancellationToken.None));
		var opened = await Runner.OpenAsync(game, CancellationToken.None);

		Assert.Equal(opened.Path, (await Runner.FindRepoAsync(Origin, CancellationToken.None))?.Path);
	}

	[Fact]
	public async Task Cloning_opens_the_new_folder_and_a_failure_says_what_git_said() {
		string source = Repo("source", null);
		string parent = _machine.CreateDirectory("src");

		var cloned = await Runner.CloneAsync(source, parent, CancellationToken.None);
		var refused = await Assert.ThrowsAsync<MachineException>(() => Runner.CloneAsync(source, parent, CancellationToken.None));

		Assert.Equal(Path.Combine(parent, "source"), cloned.Folder);
		Assert.StartsWith("destination path 'source' already exists", refused.Message, StringComparison.Ordinal);
	}

	[Fact]
	public async Task Folders_are_listed_from_where_they_were_asked_for() {
		Repo("game", Origin);

		var listing = await Runner.FoldersAsync(_machine.Path, Origin, CancellationToken.None);
		var missing = await Assert.ThrowsAsync<MachineException>(() =>
			Runner.FoldersAsync(_machine.Combine("missing"), null, CancellationToken.None));

		Assert.True(listing.Folders.Single(folder => folder.Name == "game").Match);
		Assert.Contains("missing", missing.Message, StringComparison.Ordinal);
	}

	[Fact]
	public async Task The_runners_address_reopens_what_each_browser_had_open_last() {
		var game = await Runner.OpenAsync(Repo("game", null), CancellationToken.None);
		var infra = await Runner.OpenAsync(Repo("infra", null), CancellationToken.None);
		using var phone = new Browser(_host.BaseUrl);
		await phone.SignInAsync(_token);

		Assert.Equal(infra.Path, (await phone.OpenAsync("/")).Path);
		Assert.Equal(game.Path, (await phone.OpenAsync(game.Path)).Path);
		Assert.Equal(game.Path, (await phone.OpenAsync("/")).Path);

		await _host.DisposeAsync();
		_host = await StartAsync();
		Assert.Equal(game.Path, (await phone.OpenAsync("/")).Path);
	}

	[Fact]
	public async Task A_folder_nobody_opened_has_no_address() {
		var game = await Runner.OpenAsync(Repo("game", null), CancellationToken.None);
		using var http = new HttpClient();

		using var known = await http.GetAsync($"{_host.BaseUrl}{game.Path}control/health?token={game.Token}");
		using var unknown = await http.GetAsync($"{_host.BaseUrl}/w/0123456789abcdef/control/health?token={game.Token}");

		Assert.NotEqual(HttpStatusCode.NotFound, known.StatusCode);
		Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
	}

	// Every account on a Linux or macOS machine can read every process's arguments. Windows shows them to their own only.
	[Fact]
	public async Task No_process_has_a_token_in_its_arguments() {
		if (OperatingSystem.IsWindows()) return;
		var game = await Runner.OpenAsync(Repo("game", null), CancellationToken.None);

		using var ps = Process.Start(new ProcessStartInfo("ps", ["-A", "-ww", "-o", "args="]) { RedirectStandardOutput = true })!;
		string[] processes = (await ps.StandardOutput.ReadToEndAsync()).Split('\n');

		Assert.Contains(processes, line => line.Contains($"--port {_port}", StringComparison.Ordinal));
		Assert.Contains(processes, line => line.Contains($"--workspace {game.Folder}", StringComparison.Ordinal));
		Assert.DoesNotContain(processes, line => line.Contains(_token, StringComparison.Ordinal));
		Assert.DoesNotContain(processes, line => line.Contains(game.Token, StringComparison.Ordinal));
	}

	private Task<HostHandle> StartAsync() => RunnerFixture.StartRunnerAsync(_machine.Combine(".weavie"), _port, _token);

	private string Repo(string name, string? origin) {
		string path = _machine.CreateDirectory(name);
		TempGitRepo.InitCommitted(path);
		if (origin is not null) TempGitRepo.Run(path, "remote", "add", "origin", origin);
		return path;
	}

	// Connects once: an address is only given out when its worker answers.
	private async Task<string[]> SessionReposAsync(OpenMachineWorkspace workspace) {
		using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hello = await BridgeSocket.HelloAsync(new Uri(_host.BaseUrl + workspace.Path), workspace.Token, limit.Token);
		return [.. hello.GetProperty("sessions").EnumerateArray().Select(session => session.GetProperty("repo").GetString()!)];
	}
}
