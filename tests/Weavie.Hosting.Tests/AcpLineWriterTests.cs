using System.Text;
using Weavie.AgentClientProtocol;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class AcpLineWriterTests {
	[Fact]
	public async Task ALineWrittenWhileAnotherIsFlushingWaitsForItInsteadOfOverlapping() {
		var stdin = new HeldStream();
		var writer = new AcpLineWriter(new StreamWriter(stdin, new UTF8Encoding(false)));

		var refusal = writer.WriteLineAsync("refusal");
		await stdin.Holding.Task.WaitAsync(TimeSpan.FromSeconds(10));
		var request = writer.WriteLineAsync("request");

		stdin.Release.SetResult();
		await Task.WhenAll(refusal, request).WaitAsync(TimeSpan.FromSeconds(10));
		Assert.Equal("refusal\nrequest\n", Encoding.UTF8.GetString(stdin.ToArray()).ReplaceLineEndings("\n"));
	}

	// Holds the first write in flight, as a pipe does while the agent has not drained it.
	private sealed class HeldStream : MemoryStream {
		public TaskCompletionSource Holding { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken) {
			Holding.TrySetResult();
			await Release.Task.ConfigureAwait(false);
			await base.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
		}
	}
}
