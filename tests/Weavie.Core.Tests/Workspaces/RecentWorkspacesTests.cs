using Weavie.Core.FileSystem;
using Weavie.Core.Workspaces;
using Xunit;

namespace Weavie.Core.Tests;

/// <summary>
/// <see cref="RecentWorkspaces"/>: ordering, move-to-front dedupe, persistence, removal, the
/// Changed event, and malformed-file backup + reset.
/// </summary>
public sealed class RecentWorkspacesTests {
	private const string RecentsPath = "/weavie-recents-tests/recents.json";

	private static RecentWorkspaces NewStore(InMemoryFileSystem fs) => new(fs, RecentsPath);

	private static readonly Workspace A = new Workspace.Local("/ws/a");
	private static readonly Workspace B = new Workspace.Local("/ws/b");
	private static readonly Workspace Api = new Workspace.Remote("devbox", "/srv/api", "git@github.com:example/api.git");

	[Fact]
	public void FreshStore_IsEmpty() {
		var store = NewStore(new InMemoryFileSystem());
		Assert.Empty(store.Items);
		Assert.Null(store.LastOpened);
	}

	[Fact]
	public void Add_PutsMostRecentFirst() {
		var store = NewStore(new InMemoryFileSystem());
		store.Add(A);
		store.Add(B);

		Assert.Equal([B, A], store.Items);
		Assert.Equal(B, store.LastOpened);
	}

	[Fact]
	public void Add_DedupesMovingToFront() {
		var store = NewStore(new InMemoryFileSystem());
		store.Add(A);
		store.Add(B);
		store.Add(A);

		Assert.Equal([A, B], store.Items);
	}

	[Fact]
	public void Add_PersistsAndReloads() {
		var fs = new InMemoryFileSystem();
		var store = NewStore(fs);
		store.Add(A);
		store.Add(B);

		var reloaded = NewStore(fs);
		Assert.Equal([B, A], reloaded.Items);
	}

	[Fact]
	public void Add_KeepsOneEntryForARepoOnAnotherMachine() {
		var fs = new InMemoryFileSystem();
		var store = NewStore(fs);
		store.Add(Api);
		store.Add(A);
		var elsewhere = new Workspace.Remote("gpu", "/data/api", "https://github.com/example/api");
		store.Add(elsewhere);

		Assert.Equal([elsewhere, A], store.Items);
		Assert.Equal([elsewhere, A], NewStore(fs).Items);
	}

	[Fact]
	public void Remove_DropsEntryAndPersists() {
		var fs = new InMemoryFileSystem();
		var store = NewStore(fs);
		store.Add(A);
		store.Add(B);
		store.Remove(A);

		Assert.Equal([B], store.Items);
		Assert.Equal([B], NewStore(fs).Items);
	}

	[Fact]
	public void Add_RaisesChanged() {
		var store = NewStore(new InMemoryFileSystem());
		bool raised = false;
		store.Changed += () => raised = true;

		store.Add(A);

		Assert.True(raised);
	}

	[Fact]
	public void MalformedFile_BacksUpAndResets() {
		var fs = new InMemoryFileSystem([new KeyValuePair<string, string>(RecentsPath, "{ not valid json")]);
		var store = NewStore(fs);

		Assert.Empty(store.Items);
		Assert.True(fs.FileExists(RecentsPath + ".bad"));
	}
}
