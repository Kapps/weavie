using System.IO.Pipes;
using Weavie.Core.Hooks;

namespace Weavie.Hosting.Desktop;

/// <summary>Hands the paths a launch was given to an already-running instance, when there is one.</summary>
public static class InstanceClient {
	/// <summary>
	/// Offers <paramref name="paths"/> to the <paramref name="app"/> serving <paramref name="weavieRoot"/>. Returns the
	/// running instance's answer, or null when none came: nothing is listening, or it doesn't respond.
	/// </summary>
	public static async Task<HandoffReply?> OfferAsync(
		string weavieRoot,
		string app,
		IReadOnlyList<string> paths,
		CancellationToken ct) {
		ArgumentException.ThrowIfNullOrEmpty(weavieRoot);
		ArgumentNullException.ThrowIfNull(paths);

		// The whole exchange is bounded, not just the connect: an instance that accepts and then stalls would
		// otherwise hang this launch forever, with no window and nothing said.
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
		deadline.CancelAfter(TimeSpan.FromMilliseconds(InstanceProtocol.ExchangeTimeoutMs));
		var token = deadline.Token;
		try {
			using var client = new NamedPipeClientStream(
				".", InstanceProtocol.PipeName(weavieRoot, app), PipeDirection.InOut,
				PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
			await client.ConnectAsync(InstanceProtocol.ConnectTimeoutMs, token).ConfigureAwait(false);
			var request = new HandoffRequest(
				paths,
				Environment.GetEnvironmentVariable("XDG_ACTIVATION_TOKEN") ?? string.Empty);
			await HookProtocol
				.WriteFramedAsync(client, InstanceProtocol.EncodeRequest(request), token)
				.ConfigureAwait(false);
			return await HookProtocol.ReadFramedAsync(client, token).ConfigureAwait(false) is { } reply
				? InstanceProtocol.DecodeReply(reply)
				: null;
		} catch (Exception ex) when (ex is TimeoutException or IOException or OperationCanceledException
			or UnauthorizedAccessException) {
			return null;
		}
	}
}
