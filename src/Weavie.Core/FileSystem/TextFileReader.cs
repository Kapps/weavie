using System.Text;

namespace Weavie.Core.FileSystem;

internal static class TextFileReader {
	private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

	public static bool TryRead(Stream stream, out string contents) {
		var result = new StringBuilder();
		bool valid = TryDecode(stream, chunk => result.Append(chunk));
		contents = valid ? result.ToString() : string.Empty;
		return valid;
	}

	// Match ReadLine for CR, LF and CRLF, including a CRLF split across reads.
	public static int CountLines(Stream stream) {
		int lines = 0;
		char last = '\n';
		bool valid = TryDecode(stream, chunk => {
			lines += chunk.Count('\n') + chunk.Count('\r') - chunk.Count("\r\n");
			if (last == '\r' && chunk[0] == '\n') lines--;
			last = chunk[^1];
		});
		if (!valid) return 0;
		return last is '\r' or '\n' ? lines : lines + 1;
	}

	public static ReadOnlyMemory<byte>? ReadTextBytes(Stream source) {
		using var bytes = new MemoryStream();
		using var recording = new RecordingStream(source, bytes);
		if (recording.Length > Array.MaxLength) throw new IOException("The file is too large to capture.");
		if (!TryDecode(recording, null)) return null;
		return bytes.GetBuffer().AsMemory(0, (int)bytes.Length);
	}

	private static bool TryDecode(Stream stream, Action<ReadOnlySpan<char>>? consume) {
		using var reader = new StreamReader(stream, StrictUtf8, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
		Span<char> buffer = stackalloc char[4096];
		try {
			int read;
			while ((read = reader.Read(buffer)) > 0) {
				var chunk = buffer[..read];
				if (chunk.Contains('\0')) return false;
				consume?.Invoke(chunk);
			}
		} catch (DecoderFallbackException) {
			return false;
		}
		return true;
	}

	// Preserve exactly the bytes the decoder inspected, up to the length observed when capture began.
	private sealed class RecordingStream(Stream source, MemoryStream bytes) : Stream {
		public override long Length { get; } = source.Length - source.Position;
		public override bool CanRead => true;
		public override bool CanSeek => false;
		public override bool CanWrite => false;
		public override long Position { get => bytes.Length; set => throw new NotSupportedException(); }

		public override int Read(byte[] buffer, int offset, int count) {
			var chunk = buffer.AsSpan(offset, (int)Math.Min(count, Length - Position));
			source.ReadExactly(chunk);
			bytes.Write(chunk);
			return chunk.Length;
		}

		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
		public override void SetLength(long value) => throw new NotSupportedException();
		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
		public override void Flush() { }
	}
}
