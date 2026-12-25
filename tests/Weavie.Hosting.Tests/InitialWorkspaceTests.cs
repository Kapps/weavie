using System.Text.Json;
using Weavie.Core.Configuration;
using Weavie.Core.FileSystem;
using Weavie.Core.Remote;
using Weavie.Core.Workspaces;
using Weavie.Hosting.Machines;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>
/// The launch workspace resolution shared by every GUI host: last-opened, else the explicit <c>workspace</c>
/// setting, else <c>null</c> (the welcome screen). Pins that an unset workspace never silently resolves to the
/// home directory.
/// </summary>
public sealed class InitialWorkspaceTests {
	[Fact]
	public void NoHistoryAndNoSetting_IsNull() {
		using var h = new Harness();
		Assert.Null(h.Resolve());
	}

	[Fact]
	public void LastOpenedThatExists_Wins() {
		using var h = new Harness();
		var folder = new Workspace.Local(h.MakeDir());
		h.Recents.Add(folder);
		Assert.Equal(folder, h.Resolve());
	}

	[Fact]
	public void LastOpenedOnARemoteMachine_WinsWhileTheMachineIsAdded() {
		using var h = new Harness();
		string configured = h.MakeDir();
		h.SetWorkspace(configured);
		var remote = new Workspace.Remote("devbox", "/srv/api", null);
		h.Recents.Add(remote);
		Assert.Equal(new Workspace.Local(configured), h.Resolve());

		h.Added.Add(new RemoteAgent("devbox", "http://devbox:8800", "t"));
		Assert.Equal(remote, h.Resolve());
	}

	[Fact]
	public void MissingLastOpened_FallsToExplicitSetting() {
		using var h = new Harness();
		string gone = h.MakeDir();
		h.Recents.Add(new Workspace.Local(gone)); // most-recent entry…
		Directory.Delete(gone, recursive: true); // …whose folder is now missing

		string configured = h.MakeDir();
		h.SetWorkspace(configured);
		Assert.Equal(new Workspace.Local(configured), h.Resolve());
	}

	[Fact]
	public void NoSetting_DoesNotFallBackToHome() {
		using var h = new Harness();
		// The whole point: an unset workspace is the empty state, not the user's home directory.
		Assert.Null(h.Resolve());
	}

	private sealed class Harness : IDisposable {
		private readonly TempDirectory _temp = new("weavie-iw");

		public Harness() {
			Settings = CoreSettings.CreateStore(_temp.Combine("settings.toml"), enableWatcher: false);
			Recents = new RecentWorkspaces(new LocalFileSystem(), _temp.Combine("recents.json"));
			Added = new RemoteAgentStore(new LocalFileSystem(), _temp.Combine("remote-agents.json"));
		}

		public SettingsStore Settings { get; }
		public RecentWorkspaces Recents { get; }
		public RemoteAgentStore Added { get; }

		public Workspace? Resolve() => InitialWorkspace.Resolve(Settings, Recents, new RemoteMachines(Added, null));

		public string MakeDir() => _temp.CreateDirectory("ws-" + Guid.NewGuid().ToString("n"));

		public void SetWorkspace(string dir) =>
			Settings.Set("workspace", JsonDocument.Parse("\"" + JsonEncodedText.Encode(dir) + "\"").RootElement.Clone());

		public void Dispose() {
			Settings.Dispose();
			_temp.Dispose();
		}
	}
}
