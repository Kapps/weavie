using Weavie.Core.FileSystem;
using Weavie.Core.Sessions;
using Xunit;

namespace Weavie.Core.Tests;

/// <summary>
/// Exercises <see cref="WorkspaceRailStore"/> over the in-memory filesystem: defaults, persistence across reloads,
/// no-op-on-unchanged (no rewrite, no event), and malformed-file backup + reset.
/// </summary>
public sealed class WorkspaceRailStoreTests {
	private const string StorePath = "/weavie-workspace-rail-tests/rail-state.json";

	[Fact]
	public void MalformedFile_BacksUpAndResetsToDefaults() {
		var fs = new InMemoryFileSystem();
		fs.WriteAllText(StorePath, "{ broken ");

		var store = new WorkspaceRailStore(fs, StorePath);

		Assert.True(fs.FileExists(StorePath + ".bad"));
		Assert.Equal("local", store.LastLocation);
		Assert.Null(store.Selected);
	}

	[Fact]
	public void SetLastLocation_PersistsAcrossReload() {
		var fs = new InMemoryFileSystem();
		new WorkspaceRailStore(fs, StorePath).SetLastLocation("remote:devbox");

		Assert.Equal("remote:devbox", new WorkspaceRailStore(fs, StorePath).LastLocation);
	}

	[Fact]
	public void SetLastLocation_BlankFallsBackToLocal() {
		var store = new WorkspaceRailStore(new InMemoryFileSystem(), StorePath);
		store.SetLastLocation("remote:devbox");

		store.SetLastLocation("   ");

		Assert.Equal("local", store.LastLocation);
	}

	[Fact]
	public void SetSelected_PersistsAcrossReload() {
		var fs = new InMemoryFileSystem();
		new WorkspaceRailStore(fs, StorePath).SetSelected("remote:devbox", "feature");

		Assert.Equal(
			("remote:devbox", "feature"),
			new WorkspaceRailStore(fs, StorePath).Selected);
	}

	[Fact]
	public void SetSelected_UnchangedDoesNotRewriteOrNotify() {
		var fs = new InMemoryFileSystem();
		var store = new WorkspaceRailStore(fs, StorePath);
		store.SetSelected("local", "feature");
		string afterFirst = fs.ReadAllText(StorePath);
		int changes = 0;
		store.Changed += () => changes++;

		store.SetSelected("local", "feature");

		Assert.Equal(afterFirst, fs.ReadAllText(StorePath));
		Assert.Equal(0, changes);
	}

	[Fact]
	public void SetLastLocation_Unchanged_DoesNotRewriteOrNotify() {
		var fs = new InMemoryFileSystem();
		var store = new WorkspaceRailStore(fs, StorePath);
		store.SetLastLocation("remote:devbox");
		string afterFirst = fs.ReadAllText(StorePath);
		int changes = 0;
		store.Changed += () => changes++;

		store.SetLastLocation("remote:devbox");

		Assert.Equal(afterFirst, fs.ReadAllText(StorePath)); // identical bytes — no rewrite
		Assert.Equal(0, changes);
	}
}
