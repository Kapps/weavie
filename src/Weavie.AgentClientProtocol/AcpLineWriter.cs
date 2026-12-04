namespace Weavie.AgentClientProtocol;

/// <summary>
/// The single writer of an ACP agent's stdin: each line is written and flushed whole before the next starts, because
/// a <see cref="StreamWriter"/> rejects an async write that overlaps one still in flight.
/// </summary>
internal sealed class AcpLineWriter(StreamWriter writer) {
	private readonly SemaphoreSlim _gate = new(1, 1);

	/// <summary>Writes and flushes <paramref name="line"/> after every earlier line has been flushed.</summary>
	public async Task WriteLineAsync(string line) {
		await _gate.WaitAsync().ConfigureAwait(false);
		try {
			await writer.WriteLineAsync(line).ConfigureAwait(false);
			await writer.FlushAsync().ConfigureAwait(false);
		} finally {
			_gate.Release();
		}
	}
}
