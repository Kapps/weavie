using System.Runtime.InteropServices;
using Weavie.Hosting;
using Weavie.Linux.Native;

namespace Weavie.Linux.Hosting;

/// <summary>
/// The JS &lt;-&gt; C# message bridge. Inbound via the <c>weavie</c> script-message handler to
/// <see cref="MessageReceived"/>; outbound via <see cref="Broadcast"/>. Raw-JSON bodies, matching the macOS host.
/// </summary>
internal sealed class HostBridge : IWebTransportHub {
	private IntPtr _webView;

	/// <summary>The shared document and message authentication boundary.</summary>
	public NativeBridgeSecurity Security { get; } = new();

	/// <summary>Raised with the raw JSON body of each inbound message (on the GTK main thread).</summary>
	public event Action<WebPeer, string>? MessageReceived;

	/// <inheritdoc/>
	public event Action<WebPeer>? PeerDisconnected {
		add { }
		remove { }
	}

	/// <summary>Carries messages to and from the page of <paramref name="webView"/>. Call before the page loads.</summary>
	internal void Attach(IntPtr webView) {
		_webView = webView;
		IntPtr contentManager = WebKit.webkit_web_view_get_user_content_manager(webView);
		WebKit.webkit_user_content_manager_register_script_message_handler(contentManager, "weavie", IntPtr.Zero);
		ScriptMessageCallback onScriptMessage = OnScriptMessage;
		_ = GLib.Connect(
			contentManager, "script-message-received::weavie", onScriptMessage, Marshal.GetFunctionPointerForDelegate(onScriptMessage));
		PolicyDecisionCallback onPolicy = OnPolicy;
		_ = GLib.Connect(webView, "decide-policy", onPolicy, Marshal.GetFunctionPointerForDelegate(onPolicy));
	}

	/// <summary>Drops messages from here on: the web view is about to be destroyed. GTK main thread.</summary>
	internal void Detach() => _webView = IntPtr.Zero;

	private int OnPolicy(IntPtr view, IntPtr decision, int type, IntPtr data) {
		bool deny = type == 1;
		bool mainFrame = false;
		if (type == 2) {
			string? url = Marshal.PtrToStringUTF8(WebKit.webkit_uri_response_get_uri(
				WebKit.webkit_response_policy_decision_get_response(decision)));
			mainFrame = WebKit.webkit_response_policy_decision_is_main_frame_main_resource(decision);
			deny = !Security.Allows(url, mainFrame);
		}
		if (!deny) return 0;
		WebKit.webkit_policy_decision_ignore(decision);
		NativeBridgeSecurity.ReportBlockedNavigation(mainFrame);
		return 1;
	}

	/// <summary>Pushes a raw JSON message string into the page via <c>window.__weavieReceive</c> (on the main thread).</summary>
	public void Broadcast(WebTransportMessage message) {
		string script = WebBridgeScript.Receive(message.Json);
		GtkMain.Invoke(() => {
			if (_webView != IntPtr.Zero) {
				WebKit.webkit_web_view_evaluate_javascript(
					_webView, script, -1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
			}
		});
	}

	/// <inheritdoc/>
	public void Send(WebPeer peer, WebTransportMessage message) {
		if (peer == WebPeer.Native) {
			Broadcast(message);
		}
	}

	// Main thread: extract the JS value as a string, free WebKit's copy, and forward the raw JSON body.
	private void OnScriptMessage(IntPtr manager, IntPtr jsValue, IntPtr userData) {
		if (!WebKit.jsc_value_is_string(jsValue)) return;
		IntPtr stringPtr = WebKit.jsc_value_to_string(jsValue);
		string body = Marshal.PtrToStringUTF8(stringPtr) ?? string.Empty;
		GLib.g_free(stringPtr);
		if (Security.Authenticate(body) is { } authenticated) MessageReceived?.Invoke(WebPeer.Native, authenticated);
	}
}
