using Microsoft.Web.WebView2.Core;
using Weavie.Core;

namespace Weavie.Win.Hosting;

/// <summary>The WebView2 environment every Weavie window shares; one user-data folder admits only one set of options.</summary>
internal static class WebViewEnvironment {
	/// <summary>
	/// Starts the WebView2 runtime over a writable user-data folder (<c>~/.weavie/internals/webview2</c>; the exe
	/// may live under Program Files), letting pages play sound unprompted so an attention sound needs no click.
	/// </summary>
	public static Task<CoreWebView2Environment> CreateAsync() {
		string userDataFolder = WeaviePaths.Internal("webview2");
		Directory.CreateDirectory(userDataFolder);
		return CoreWebView2Environment.CreateAsync(
			browserExecutableFolder: null,
			userDataFolder,
			new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required"));
	}
}
