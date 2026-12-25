using Weavie.Core.FileSystem;
using Weavie.Core.Sessions;
using Xunit;

namespace Weavie.Core.Tests;

/// <summary>
/// Exercises <see cref="RailStateStore"/> over the in-memory filesystem: defaults, panel layout
/// persistence across reloads, no-op-on-unchanged, change notifications, and malformed-file backup + reset.
/// </summary>
public sealed class RailStateStoreTests {
	private const string StorePath = "/weavie-rail-state-tests/rail-state.json";

	[Fact]
	public void Defaults_PinnedAndCollapsed() {
		var store = new RailStateStore(new InMemoryFileSystem(), StorePath);

		Assert.True(store.PanelPinned);
		Assert.True(store.ParkedCollapsed);
	}

	[Fact]
	public void SetPanelPinned_PersistsAcrossReload_AndNotifiesOnlyOnChange() {
		var fs = new InMemoryFileSystem();
		var store = new RailStateStore(fs, StorePath);
		int changes = 0;
		store.Changed += () => changes++;

		store.SetPanelPinned(false);
		store.SetPanelPinned(false);

		Assert.Equal(1, changes);
		Assert.False(new RailStateStore(fs, StorePath).PanelPinned);
	}

	[Fact]
	public void SetPanelWidth_PersistsAcrossReload() {
		var fs = new InMemoryFileSystem();
		Assert.Equal(RailStateStore.DefaultPanelWidth, new RailStateStore(fs, StorePath).PanelWidth);

		new RailStateStore(fs, StorePath).SetPanelWidth(240);

		Assert.Equal(240, new RailStateStore(fs, StorePath).PanelWidth);
	}

	[Fact]
	public void SetFullscreenWidth_PersistsAcrossReload() {
		var fs = new InMemoryFileSystem();
		Assert.Equal(RailStateStore.DefaultFullscreenWidth, new RailStateStore(fs, StorePath).FullscreenWidth);

		new RailStateStore(fs, StorePath).SetFullscreenWidth(900);

		Assert.Equal(900, new RailStateStore(fs, StorePath).FullscreenWidth);
	}

	[Fact]
	public void SetPeekWidth_PersistsAcrossReload() {
		var fs = new InMemoryFileSystem();
		Assert.Equal(RailStateStore.DefaultPeekWidth, new RailStateStore(fs, StorePath).PeekWidth);

		new RailStateStore(fs, StorePath).SetPeekWidth(860);

		Assert.Equal(860, new RailStateStore(fs, StorePath).PeekWidth);
	}

	[Fact]
	public void Changed_FiresOnRealChange() {
		var store = new RailStateStore(new InMemoryFileSystem(), StorePath);
		int changes = 0;
		store.Changed += () => changes++;

		store.SetPanelWidth(240);
		store.SetParkedCollapsed(false);

		Assert.Equal(2, changes);
	}

	[Fact]
	public void MalformedFile_BacksUpAndResets() {
		var fs = new InMemoryFileSystem();
		fs.WriteAllText(StorePath, "{ broken ");

		var store = new RailStateStore(fs, StorePath);

		Assert.True(fs.FileExists(StorePath + ".bad"));
		Assert.True(store.ParkedCollapsed);
	}

	[Fact]
	public void SetParkedCollapsed_PersistsAcrossReload() {
		var fs = new InMemoryFileSystem();
		new RailStateStore(fs, StorePath).SetParkedCollapsed(false);

		Assert.False(new RailStateStore(fs, StorePath).ParkedCollapsed);
	}
}
