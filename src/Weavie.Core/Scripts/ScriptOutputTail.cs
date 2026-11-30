using Weavie.Core.Processes;

namespace Weavie.Core.Scripts;

/// <summary>The last <see cref="Capacity"/> bytes of a run's merged stdout and stderr, and how many earlier bytes it dropped.</summary>
public sealed class ScriptOutputTail : IProcessOutputSink {
	/// <summary>How many bytes of output a run keeps.</summary>
	public const int Capacity = 64 * 1024;

	private readonly Lock _gate = new();
	private readonly byte[] _ring = new byte[Capacity];
	private long _total;

	/// <summary>How many bytes were dropped from the front.</summary>
	public long DroppedBytes {
		get { lock (_gate) return Math.Max(0, _total - Capacity); }
	}

	/// <inheritdoc/>
	public void Write(ProcessOutputStream stream, ReadOnlySpan<byte> chunk) {
		lock (_gate) {
			var kept = chunk.Length > Capacity ? chunk[^Capacity..] : chunk;
			int offset = (int)((_total + chunk.Length - kept.Length) % Capacity);
			int first = Math.Min(kept.Length, Capacity - offset);
			kept[..first].CopyTo(_ring.AsSpan(offset));
			kept[first..].CopyTo(_ring);
			_total += chunk.Length;
		}
	}

	/// <summary>The kept output, decoded.</summary>
	public string Text() {
		lock (_gate) {
			if (_total <= Capacity) return ProcessOutput.Decode(_ring, 0, (int)_total);
			int start = (int)(_total % Capacity);
			return ProcessOutput.Decode([.. _ring.AsSpan(start), .. _ring.AsSpan(0, start)]);
		}
	}
}
