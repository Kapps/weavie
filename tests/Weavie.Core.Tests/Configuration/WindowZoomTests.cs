using Weavie.Core.Commands;
using Weavie.Core.Configuration;
using Xunit;

namespace Weavie.Core.Tests;

public sealed class WindowZoomTests {
	[Fact]
	public void WindowZoom_StepsFromCustomPercentAndResetsOnlyItsOwnSetting() {
		using var dir = new TempDirectory("weavie-window-zoom");
		string path = dir.Combine("settings.toml");
		File.WriteAllText(path, "window.zoomPercent = 121\neditor.font.size = 19\nterminal.font.size = 15\ninterface.font.size = 12\n");
		using var store = CoreSettings.CreateStore(path, false);

		WindowZoom.Adjust(store, CoreCommands.ZoomIn);
		Assert.Equal(125, store.RequireInt(WindowZoom.Percent));
		WindowZoom.Adjust(store, CoreCommands.ZoomOut);
		Assert.Equal(110, store.RequireInt(WindowZoom.Percent));
		WindowZoom.Adjust(store, CoreCommands.ResetZoom);

		Assert.Equal(100, store.RequireInt(WindowZoom.Percent));
		Assert.Equal(SettingSource.Default, store.Resolve(WindowZoom.Percent).Source);
		Assert.Equal(19, store.RequireInt(FontSettings.EditorSize));
		Assert.Equal(15, store.RequireInt(FontSettings.TerminalSize));
		Assert.Equal(12, store.RequireInt(FontSettings.InterfaceSize));
	}
}
