using System.Text;

namespace Weavie.Scripts;

/// <summary>The last <see cref="Capacity"/> bytes of a run's merged stdout and stderr, and how many earlier bytes it dropped.</summary>
public sealed class ScriptOutputTail {
	/// <summary>How many bytes of output a run keeps.</summary>
	public const int Capacity = 64 * 1024;

	private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
	private readonly Lock _gate = new();
	private readonly byte[] _ring = new byte[Capacity];
	private long _total;

	/// <summary>How many bytes were dropped from the front.</summary>
	public long DroppedBytes {
		get { lock (_gate) return Math.Max(0, _total - Capacity); }
	}

	/// <summary>Appends one chunk of raw output, valid only for the call.</summary>
	public void Write(ReadOnlySpan<byte> chunk) {
		lock (_gate) {
			var kept = chunk.Length > Capacity ? chunk[^Capacity..] : chunk;
			int offset = (int)((_total + chunk.Length - kept.Length) % Capacity);
			int first = Math.Min(kept.Length, Capacity - offset);
			kept[..first].CopyTo(_ring.AsSpan(offset));
			kept[first..].CopyTo(_ring);
			_total += chunk.Length;
		}
	}

	/// <summary>The kept output, decoded as UTF-8, as a reader over the pipe would: a leading byte-order mark selects the encoding.</summary>
	public string Text() {
		lock (_gate) {
			if (_total <= Capacity) return Decode(_ring, (int)_total);
			int start = (int)(_total % Capacity);
			return Decode([.. _ring.AsSpan(start), .. _ring.AsSpan(0, start)], Capacity);
		}
	}

	private static string Decode(byte[] bytes, int count) {
		if (count == 0) return string.Empty;
		using var reader = new StreamReader(new MemoryStream(bytes, 0, count, writable: false), Utf8, detectEncodingFromByteOrderMarks: true);
		return reader.ReadToEnd();
	}
}
