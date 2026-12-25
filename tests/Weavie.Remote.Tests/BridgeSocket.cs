using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Xunit;
using ZstdSharp;

namespace Weavie.Remote.Tests;

/// <summary>A page's end of a workspace's bridge: compressed envelopes over a real WebSocket.</summary>
internal static class BridgeSocket {
	/// <summary>Connects to the bridge of the workspace served at <paramref name="workspace"/>.</summary>
	public static async Task<ClientWebSocket> ConnectAsync(Uri workspace, string token, CancellationToken ct) {
		var socket = new ClientWebSocket();
		await socket.ConnectAsync(new Uri($"ws://{workspace.Authority}{workspace.AbsolutePath}weavie-bridge?token={token}"), ct);
		return socket;
	}

	/// <summary>What the workspace served at <paramref name="workspace"/> answers a page that connects.</summary>
	public static async Task<JsonElement> HelloAsync(Uri workspace, string token, CancellationToken ct) {
		using var socket = await ConnectAsync(workspace, token, ct);
		await SendAsync(socket, HelloEnvelope("hello"), ct);
		var response = await ReceiveAsync(socket, root => IsEnvelope(root, "host", "response", "connection", "hello", "hello"), ct);
		return response.GetProperty("payload");
	}

	public static async Task SendAsync(ClientWebSocket socket, string json, CancellationToken ct) {
		using var compressor = new Compressor(3);
		await socket.SendAsync(compressor.Wrap(Encoding.UTF8.GetBytes(json)).ToArray(), WebSocketMessageType.Binary, endOfMessage: true, ct);
	}

	public static string HelloEnvelope(string requestId) =>
		JsonSerializer.Serialize(new {
			scope = "host",
			session = (object?)null,
			kind = "request",
			requestId,
			feature = "connection",
			name = "hello",
			payload = new { },
			error = (string?)null,
		});

	public static bool IsEnvelope(
		JsonElement root,
		string scope,
		string kind,
		string feature,
		string name,
		string? requestId) =>
		root.GetProperty("scope").GetString() == scope
		&& root.GetProperty("kind").GetString() == kind
		&& root.GetProperty("feature").GetString() == feature
		&& root.GetProperty("name").GetString() == name
		&& (requestId is null
			? root.GetProperty("requestId").ValueKind == JsonValueKind.Null
			: root.GetProperty("requestId").GetString() == requestId);

	public static async Task<JsonElement> ReceiveAsync(
		ClientWebSocket socket,
		Func<JsonElement, bool> matches,
		CancellationToken ct) {
		byte[] buffer = new byte[64 * 1024];
		using var message = new MemoryStream();
		while (socket.State == WebSocketState.Open) {
			var result = await socket.ReceiveAsync(buffer, ct);
			if (result.MessageType == WebSocketMessageType.Close) {
				break;
			}

			message.Write(buffer, 0, result.Count);
			if (!result.EndOfMessage) {
				continue;
			}

			Assert.Equal(WebSocketMessageType.Binary, result.MessageType);
			using var decompressor = new Decompressor();
			using var document = JsonDocument.Parse(
				decompressor.Unwrap(message.GetBuffer().AsSpan(0, (int)message.Length)).ToArray());
			message.SetLength(0);
			if (matches(document.RootElement)) {
				return document.RootElement.Clone();
			}
		}

		throw new InvalidOperationException("The WebSocket closed before the expected envelope arrived.");
	}
}
