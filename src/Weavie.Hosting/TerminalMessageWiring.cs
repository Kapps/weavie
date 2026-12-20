using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

internal static class TerminalMessageWiring {
	public static IDisposable Wire(
		MessageFeatureChannel messages,
		TerminalController terminal,
		Action<bool, Action> acceptInput,
		Action<int, int> resized) {
		ArgumentNullException.ThrowIfNull(messages);
		ArgumentNullException.ThrowIfNull(terminal);
		ArgumentNullException.ThrowIfNull(acceptInput);
		ArgumentNullException.ThrowIfNull(resized);
		return new TerminalMessageHandlers([
			messages.Handle("input", MessageActivity.ActionFailed("Sending input to the terminal"), WireJson.Default.TerminalInputMessage, (message, _) => {
				byte[] data = Convert.FromBase64String(message.DataB64);
				acceptInput(message.UserInitiated, () => terminal.Write(data));
				return Task.CompletedTask;
			}),
			messages.Handle("resize", MessageActivity.ActionFailed("Resizing the terminal"), WireJson.Default.TerminalSizeMessage, (message, _) => {
				Validate(message);
				terminal.Resize(message.Columns, message.Rows);
				resized(message.Columns, message.Rows);
				return Task.CompletedTask;
			}),
			messages.Handle("repaint", MessageActivity.ActionFailed("Repainting the terminal"), WireJson.Default.EmptyPayload, (_, _) => {
				terminal.Repaint();
				return Task.CompletedTask;
			}),
			messages.HandleOwned("ready", MessageActivity.ActionFailed("Starting the terminal"), WireJson.Default.TerminalSizeMessage, (message, peer, _) => {
				Validate(message);
				terminal.OnReady(messages.Target(peer), message.Columns, message.Rows);
				return Task.CompletedTask;
			}),
			messages.Handle("cwd", MessageActivity.ActionFailed("Updating the terminal folder"), WireJson.Default.TerminalCwdMessage, (message, _) => {
				terminal.OnCwdReported(message.Cwd);
				return Task.CompletedTask;
			}),
		]);
	}

	// A size outside what a PTY can take (ConPTY's is a short) is invalid input.
	private static void Validate(TerminalSizeMessage size) {
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size.Columns);
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size.Rows);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(size.Columns, short.MaxValue);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(size.Rows, short.MaxValue);
	}

	private sealed class TerminalMessageHandlers(IReadOnlyList<IDisposable> handlers) : IDisposable {
		public void Dispose() {
			foreach (var handler in handlers) {
				handler.Dispose();
			}
		}
	}

	internal sealed record TerminalInputMessage(string DataB64, bool UserInitiated);
	internal sealed record TerminalSizeMessage(int Columns, int Rows);
	internal sealed record TerminalCwdMessage(string Cwd);
}
