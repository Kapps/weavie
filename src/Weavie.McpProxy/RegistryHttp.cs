using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;

// The Streamable HTTP client side of Weavie's registry, compiled into both the MCP proxy and the weavie CLI.
internal static class RegistryHttp {
	public const string SessionHeader = "Mcp-Session-Id";

	// A tool call may block for as long as its work takes; the caller's cancellation owns its lifetime.
	public static HttpClient CreateClient() => new() { Timeout = Timeout.InfiniteTimeSpan };

	public static string? Environment(string name) =>
		System.Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;

	// Posts one JSON-RPC message; the response is returned once its headers arrive.
	public static async Task<HttpResponseMessage> PostAsync(
		HttpClient client, string url, string token, string message, string? sessionId, CancellationToken cancellationToken) {
		using var request = new HttpRequestMessage(HttpMethod.Post, url) {
			Content = new StringContent(message, Encoding.UTF8, "application/json"),
		};
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
		request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
		if (sessionId is not null) request.Headers.TryAddWithoutValidation(SessionHeader, sessionId);
		return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
	}

	// Each event's JSON-RPC message, as the server writes it.
	public static async IAsyncEnumerable<string> EventsAsync(
		HttpResponseMessage response, [EnumeratorCancellation] CancellationToken cancellationToken) {
		using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
		using var reader = new StreamReader(stream, Encoding.UTF8);
		while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line) {
			if (line.StartsWith("data:", StringComparison.Ordinal)) yield return line[5..].TrimStart();
		}
	}
}
