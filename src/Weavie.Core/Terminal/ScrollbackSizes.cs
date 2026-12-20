namespace Weavie.Core.Terminal;

/// <summary>A stretch of replayed PTY output and the size the PTY painted it at.</summary>
public sealed record ScrollbackSegment(int Columns, int Rows, byte[] Bytes);

/// <summary>
/// The PTY sizes a <see cref="ScrollbackLog"/>'s live stream was painted at, kept as byte offsets beside the log so
/// child output can never forge one. A change takes effect at the first point after it where the stream sits between
/// control sequences and characters, so a replay can resize there. Not thread-safe: the owning log serializes it.
/// </summary>
internal sealed class ScrollbackSizes {
	private readonly List<(long Offset, int Columns, int Rows)> _marks = [];
	private TerminalModeTracker _stream = new();
	private bool _midCharacter;
	private (int Columns, int Rows)? _pending;

	/// <summary>A new process starts painting at <paramref name="offset"/>; earlier sizes no longer apply.</summary>
	public void Start(long offset, int columns, int rows) {
		_marks.Clear();
		_marks.Add((offset, columns, rows));
		_stream = new();
		_midCharacter = false;
		_pending = null;
	}

	/// <summary>The PTY resized with the stream <paramref name="length"/> bytes long.</summary>
	public void Resize(long length, int columns, int rows) {
		if (_marks.Count == 0) throw new InvalidOperationException("A PTY size was recorded before its process started.");
		_pending = (_marks[^1].Columns, _marks[^1].Rows) == (columns, rows) ? null : (columns, rows);
		if (_pending is null) return;
		if (!_midCharacter && _stream.AtSequenceBoundary) Mark(length);
	}

	/// <summary>
	/// Follows output appended at file <paramref name="offset"/>, of which the first <paramref name="unwritten"/> bytes
	/// finished a sequence the cap had cut and were not written.
	/// </summary>
	public void Append(long offset, ReadOnlySpan<byte> data, int unwritten) {
		int fed = 0;
		if (_pending is not null) {
			fed = _stream.ConsumeSequenceTail(data);
			while (_midCharacter && fed < data.Length && (data[fed] & 0xC0) == 0x80) fed++;
			if (_stream.AtSequenceBoundary && fed < data.Length) Mark(offset + Math.Max(0, fed - unwritten));
		}

		_stream.Feed(data[fed..]);
		_midCharacter = EndsMidCharacter(data);
		if (_pending is not null && !_midCharacter && _stream.AtSequenceBoundary) Mark(offset + data.Length - unwritten);
	}

	/// <summary>The log dropped its first <paramref name="keepFrom"/> bytes; the size in force there now starts it.</summary>
	public void Trim(long keepFrom) {
		int inForce = _marks.FindLastIndex(mark => mark.Offset <= keepFrom);
		if (inForce > 0) _marks.RemoveRange(0, inForce);
		for (int i = 0; i < _marks.Count; i++) {
			_marks[i] = _marks[i] with { Offset = Math.Max(0, _marks[i].Offset - keepFrom) };
		}
	}

	/// <summary>The log was emptied mid-stream; the size in force applies from its start.</summary>
	public void Clear() {
		if (_marks.Count == 0) return;
		var inForce = _marks[^1];
		_marks.Clear();
		_marks.Add(inForce with { Offset = 0 });
	}

	/// <summary>Splits the live stream, starting at file <paramref name="liveOffset"/>, at each size change.</summary>
	public List<ScrollbackSegment> Split(ReadOnlySpan<byte> lead, ReadOnlySpan<byte> live, long liveOffset) {
		if (_marks.Count == 0) throw new InvalidOperationException("A replay was built before any process started.");
		var segments = new List<ScrollbackSegment>(_marks.Count);
		for (int i = 0; i < _marks.Count; i++) {
			int from = i == 0 ? 0 : Index(_marks[i].Offset, liveOffset, live.Length);
			int to = i + 1 < _marks.Count ? Index(_marks[i + 1].Offset, liveOffset, live.Length) : live.Length;
			byte[] bytes = i == 0 ? [.. lead, .. live[from..to]] : live[from..to].ToArray();
			segments.Add(new(_marks[i].Columns, _marks[i].Rows, bytes));
		}

		return segments;
	}

	private static int Index(long offset, long liveOffset, int length) => (int)Math.Clamp(offset - liveOffset, 0, length);

	private void Mark(long offset) {
		var (columns, rows) = _pending!.Value;
		_pending = null;
		if (_marks.Count > 1 && _marks[^1].Offset == offset) _marks.RemoveAt(_marks.Count - 1);
		if (_marks[^1].Offset == offset) _marks[^1] = (offset, columns, rows);
		else if ((_marks[^1].Columns, _marks[^1].Rows) != (columns, rows)) _marks.Add((offset, columns, rows));
	}

	// Whether the chunk stops inside a UTF-8 character, which a resize must not split.
	private static bool EndsMidCharacter(ReadOnlySpan<byte> data) {
		int continuations = 0;
		int i = data.Length - 1;
		while (i >= 0 && continuations < 3 && (data[i] & 0xC0) == 0x80) {
			i--;
			continuations++;
		}

		if (i < 0) return false;
		int needed = data[i] >= 0xF0 ? 3 : data[i] >= 0xE0 ? 2 : data[i] >= 0xC0 ? 1 : 0;
		return continuations < needed;
	}
}
