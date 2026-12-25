using Weavie.Core.FileSystem;
using Weavie.Core.Remote;
using Weavie.Core.Workspaces;
using Weavie.Hosting.Desktop;
using Weavie.Hosting.Machines;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class WorkspaceOpenerTests : IDisposable, IWorkspaceApp<WorkspaceOpenerTests.Window> {
	private readonly TempDirectory _root = new("weavie-opener");
	private readonly List<Window> _windows = [];
	private readonly List<string> _did = [];
	private readonly RecentWorkspaces _recents;
	private readonly WorkspaceOpener<Window> _opener;

	public WorkspaceOpenerTests() {
		var files = new LocalFileSystem();
		_recents = new RecentWorkspaces(files, _root.Combine("recents.json"));
		_opener = new WorkspaceOpener<Window>(this, new RemoteMachines(new RemoteAgentStore(files, _root.Combine("machines.json")), null), _recents);
	}

	IEnumerable<Window> IWorkspaceApp<Window>.Workspaces => _windows;

	void IWorkspaceApp<Window>.RefreshHome() => _did.Add("refresh home");

	void IWorkspaceApp<Window>.CloseHome() => _did.Add("close home");

	void IWorkspaceApp<Window>.Tell(string level, string message, string detail) => _did.Add($"{level}: {message}");

	public void Dispose() => _root.Dispose();

	[Fact]
	public void EachWorkspaceGetsOneWindowAndTheHomeScreenCloses() {
		var weavie = Folder("weavie");
		var game = Folder("game");

		var first = Open(weavie);
		Assert.NotSame(first, Open(game));
		Assert.Same(first, Open(weavie));

		Assert.Equal(["create weavie", "close home", "create game", "close home", "focus weavie", "close home"], _did);
		Assert.Equal([weavie, game], _recents.Items);
	}

	[Fact]
	public void AWorkspaceThatCantBeOpenedLeavesTheRecentListAndTheUserIsTold() {
		var gone = new Workspace.Local(_root.Combine("gone"));
		var elsewhere = new Workspace.Remote("devbox", "/src/weavie", null);
		_recents.Add(gone);
		_recents.Add(elsewhere);

		Assert.Null(Open(gone));
		Assert.Null(Open(elsewhere));

		Assert.Empty(_recents.Items);
		Assert.Equal(["refresh home", $"warn: Couldn't open {gone.Label}", "refresh home", $"warn: Couldn't open {elsewhere.Label}"], _did);
	}

	[Fact]
	public void AWindowThatFailsToStartIsNotRemembered() {
		Assert.Null(_opener.Open(Folder("weavie"), _ => { }, () => null));

		Assert.Empty(_recents.Items);
		Assert.Empty(_did);
	}

	private Workspace.Local Folder(string name) => new(_root.CreateDirectory(name));

	private Window? Open(Workspace workspace) => _opener.Open(
		workspace,
		window => _did.Add($"focus {window.Workspace.Label}"),
		() => {
			_did.Add($"create {workspace.Label}");
			var window = new Window(workspace);
			_windows.Add(window);
			return window;
		});

	public sealed record Window(Workspace Workspace) : IWorkspaceWindow {
		public bool Shows(Workspace workspace) => workspace.Id == Workspace.Id;
	}
}
