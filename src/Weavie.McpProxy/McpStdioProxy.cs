using System.Collections.Concurrent;
using System.Net;

internal static class McpStdioProxy {
	public static async Task<int> RunAsync() {
		string url = RequiredEnvironment("WEAVIE_MCP_URL");
		string token = RequiredEnvironment("WEAVIE_MCP_TOKEN");
		using var client = RegistryHttp.CreateClient();
		using var cancellation = new CancellationTokenSource();
		using var outputGate = new SemaphoreSlim(1, 1);
		var session = new McpSession();
		var requests = new ConcurrentDictionary<Task, byte>();
		var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		while (true) {
			var read = Console.In.ReadLineAsync(cancellation.Token).AsTask();
			var completed = await Task.WhenAny(read, failed.Task).ConfigureAwait(false);
			if (completed == failed.Task) await failed.Task.ConfigureAwait(false);
			string? message = await read.ConfigureAwait(false);
			if (message is null) {
				cancellation.Cancel();
				try {
					await Task.WhenAll(requests.Keys).ConfigureAwait(false);
				} catch (OperationCanceledException) when (cancellation.IsCancellationRequested) {
				}
				return 0;
			}
			if (message.Length == 0) continue;
			var request = RelayAsync(client, url, token, message, session, outputGate, cancellation.Token);
			requests.TryAdd(request, 0);
			_ = request.ContinueWith(
				faulted => {
					requests.TryRemove(faulted, out _);
					var error = faulted.Exception?.InnerException
						?? new InvalidOperationException("An MCP proxy request failed.");
					if (failed.TrySetException(error)) cancellation.Cancel();
				},
				CancellationToken.None,
				TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
				TaskScheduler.Default);
			_ = request.ContinueWith(
				completed => requests.TryRemove(completed, out _),
				CancellationToken.None,
				TaskContinuationOptions.NotOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
				TaskScheduler.Default);
		}
	}

	private static async Task RelayAsync(
		HttpClient client,
		string url,
		string token,
		string message,
		McpSession session,
		SemaphoreSlim outputGate,
		CancellationToken cancellationToken) {
		using var response = await RegistryHttp.PostAsync(client, url, token, message, session.Id, cancellationToken).ConfigureAwait(false);
		if (response.Headers.TryGetValues(RegistryHttp.SessionHeader, out var values)) {
			session.Adopt(values.Single());
		}
		if (response.StatusCode == HttpStatusCode.Accepted) return;
		response.EnsureSuccessStatusCode();
		await foreach (string relayed in RegistryHttp.EventsAsync(response, cancellationToken).ConfigureAwait(false)) {
			await WriteAsync(relayed, outputGate, cancellationToken).ConfigureAwait(false);
		}
	}

	private static async Task WriteAsync(
		string message,
		SemaphoreSlim outputGate,
		CancellationToken cancellationToken) {
		await outputGate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try {
			await Console.Out.WriteLineAsync(message).ConfigureAwait(false);
			await Console.Out.FlushAsync(cancellationToken).ConfigureAwait(false);
		} finally {
			outputGate.Release();
		}
	}

	private static string RequiredEnvironment(string name) =>
		RegistryHttp.Environment(name) ?? throw new InvalidOperationException($"The MCP proxy requires {name}.");

	private sealed class McpSession {
		private readonly object _gate = new();
		private string? _id;

		public string? Id {
			get { lock (_gate) return _id; }
		}

		public void Adopt(string id) {
			lock (_gate) {
				if (_id is not null && !string.Equals(_id, id, StringComparison.Ordinal)) {
					throw new InvalidOperationException("The MCP server changed its session id.");
				}
				_id = id;
			}
		}
	}
}
