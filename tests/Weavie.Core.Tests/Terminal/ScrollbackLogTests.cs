using System.Text;
using Weavie.Core.Terminal;
using Xunit;

namespace Weavie.Core.Tests;

/// <summary>
/// Exercises <see cref="ScrollbackLog"/> over real temp files (it is not behind <c>IFileSystem</c>): raw
/// replay of live output, boundary splitting faded history from live, escape sanitization, cap trimming at a
/// newline, a reopened log fading prior content, and an unwritable path disabling the log instead of throwing.
/// </summary>
public sealed class ScrollbackLogTests : IDisposable {
	private readonly TempDirectory _dir = new("weavie-scrollback-tests");

	private string LogPath => _dir.Combine("shell.log");

	public void Dispose() => _dir.Dispose();

	private static byte[] Bytes(string s) => Encoding.UTF8.GetBytes(s);

	private static string Text(IReadOnlyList<ScrollbackSegment>? replay) =>
		string.Concat(Assert.IsAssignableFrom<IReadOnlyList<ScrollbackSegment>>(replay).Select(segment => Encoding.UTF8.GetString(segment.Bytes)));

	private static string[] Segments(ScrollbackLog log) =>
		[.. log.BuildReplay()!.Select(segment => $"{segment.Columns}x{segment.Rows}:{Encoding.UTF8.GetString(segment.Bytes)}")];

	[Fact]
	public void EmptyLog_BuildReplay_IsEmpty() {
		using var log = new ScrollbackLog(LogPath, 4096);
		log.MarkBoundary(80, 24);
		Assert.Equal(["80x24:"], Segments(log));
	}

	[Fact]
	public void FreshRun_ReplaysLiveBytesRaw_NoFade() {
		using var log = new ScrollbackLog(LogPath, 4096);
		log.MarkBoundary(80, 24);              // boundary 0; nothing logged yet
		log.Append(Bytes("hello\r\n"));

		// Boundary 0 → no faded region, no dim prefix/separator: live bytes verbatim.
		Assert.Equal("hello\r\n", Text(log.BuildReplay()));
	}

	[Fact]
	public void Boundary_SplitsFadedHistoryFromLive() {
		using var log = new ScrollbackLog(LogPath, 4096);
		log.Append(Bytes("old-run\r\n")); // before the boundary
		log.MarkBoundary(80, 24);               // new process starts
		log.Append(Bytes("new-run\r\n")); // live output

		string replay = Text(log.BuildReplay());

		Assert.Contains("old-run", replay);
		Assert.Contains("new-run", replay);
		Assert.Contains("[90m", replay);      // faded region dimmed
		Assert.Contains("session resumed", replay); // faded/live separator

		// Live region after the separator, faded region before.
		int sep = replay.IndexOf("session resumed", StringComparison.Ordinal);
		Assert.Contains("old-run", replay[..sep]);
		Assert.DoesNotContain("new-run", replay[..sep]);
		Assert.Contains("new-run", replay[sep..]);
	}

	[Fact]
	public void FadedRegion_IsSanitized_DropsInnerEscapes() {
		using var log = new ScrollbackLog(LogPath, 4096);
		log.Append(Bytes("[31mred[0m\r\n")); // colored output before boundary
		log.MarkBoundary(80, 24);
		log.Append(Bytes("live"));

		string replay = Text(log.BuildReplay());

		Assert.Contains("red", replay);          // text survives
		Assert.DoesNotContain("[31m", replay);   // inner color escape stripped (would override the dim)
	}

	[Fact]
	public void SanitizeForFaded_StripsCsiAndOsc_KeepsPrintableAndWhitespace() {
		byte[] input = Bytes("a[1;31mb]0;window titlec\td\r\n");
		Assert.Equal("abc\td\r\n", Encoding.UTF8.GetString(ScrollbackLog.SanitizeForFaded(input)));
	}

	[Fact]
	public void SanitizeForFaded_StripsOscTerminatedByStringTerminator() {
		// OSC ended by ST (ESC \) instead of BEL must be consumed whole, leaving only the surrounding text.
		byte[] input = [(byte)'a', 0x1b, (byte)']', (byte)'0', (byte)';', (byte)'t', 0x1b, (byte)'\\', (byte)'b'];
		Assert.Equal("ab", Encoding.UTF8.GetString(ScrollbackLog.SanitizeForFaded(input)));
	}

	[Fact]
	public void SanitizeForFaded_DropsStrayControlBytes() {
		// Bare control bytes (BEL, backspace, NUL, US) outside any escape must not survive into faded history.
		byte[] input = [(byte)'a', 0x07, 0x08, 0x00, 0x1f, (byte)'b'];
		Assert.Equal("ab", Encoding.UTF8.GetString(ScrollbackLog.SanitizeForFaded(input)));
	}

	[Fact]
	public void Append_PastTwiceCap_TrimsFrontAtNewline_StaysBounded() {
		const int cap = 200;
		using var log = new ScrollbackLog(LogPath, cap);
		log.MarkBoundary(80, 24);
		// 100 lines × 10 bytes ≈ 1000 bytes >> 2*cap, forcing repeated trims.
		for (int i = 0; i < 100; i++) {
			log.Append(Bytes($"line-{i:0000}\n"));
		}

		long size = new FileInfo(LogPath).Length;
		Assert.True(size <= 2 * cap, $"file should stay within twice the cap ({2 * cap}), was {size}");

		string remaining = Text(log.BuildReplay());
		Assert.Contains("line-0099", remaining);       // newest kept
		Assert.DoesNotContain("line-0000", remaining); // oldest trimmed
		Assert.StartsWith("line-", remaining);         // cut landed on a line boundary
	}

	[Fact]
	public void TrimmedModesPrecedeRetainedBytesAndEndAtTheProcessBoundary() {
		using var log = new ScrollbackLog(LogPath, 32);
		log.MarkBoundary(80, 24);
		byte[] output = Bytes("\x1b[?2004h" + new string('a', 64) + "\nkept\x1b[");
		log.Append(output);
		Assert.Equal("\x1b[?2004hkept\x1b[", Text(log.BuildReplay()));

		log.MarkBoundary(80, 24);
		log.Append(Bytes("next"));
		Assert.DoesNotContain("\x1b[?2004h", Text(log.BuildReplay()));
	}

	[Fact]
	public void RetainedBufferSwitchTakesEffectWhereItWasWritten() {
		using var log = new ScrollbackLog(LogPath, 32);
		log.MarkBoundary(80, 24);
		byte[] output = Bytes(new string('x', 80) + "\nnormal\x1b[?1049halt");
		log.Append(output);

		Assert.Equal("normal\x1b[?1049halt", Text(log.BuildReplay()));
	}

	[Fact]
	public void ModesSurviveATrimInsideTheirControlSequence() {
		using var log = new ScrollbackLog(LogPath, 12);
		log.MarkBoundary(80, 24);
		byte[] output = Bytes(new string('x', 16) + "\x1b[?2004habcdefgh");
		log.Append(output);

		Assert.Equal("\x1b[?2004habcdefgh", Text(log.BuildReplay()));
	}

	[Fact]
	public void TrimmedControlCompletesAcrossAppends() {
		using var log = new ScrollbackLog(LogPath, 12);
		log.MarkBoundary(80, 24);
		log.Append(Bytes("\x1b]2;" + new string('t', 32)));
		log.Append(Bytes("itle\x07prompt"));

		Assert.Equal("\x1b]0;" + new string('t', 32) + "itle\x07prompt", Text(log.BuildReplay()));
	}

	[Fact]
	public void ReplaySplitsWhereThePtySizeChanged() {
		using var log = new ScrollbackLog(LogPath, 4096);
		log.Append(Bytes("old\r\n"));
		log.MarkBoundary(52, 15);
		log.Append(Bytes("frame-a"));
		log.RecordSize(52, 15);
		log.RecordSize(44, 11);
		log.RecordSize(44, 12);
		log.Append(Bytes("frame-b"));

		string[] segments = Segments(log);
		Assert.Equal(2, segments.Length);
		Assert.StartsWith("52x15:\x1b[90mold", segments[0]);
		Assert.EndsWith("frame-a", segments[0]);
		Assert.Equal("44x12:frame-b", segments[1]);
	}

	[Fact]
	public void AResizeDuringASequenceOrCharacterTakesEffectWhereItEnds() {
		using var log = new ScrollbackLog(LogPath, 4096);
		log.MarkBoundary(80, 24);
		log.Append(Bytes("\x1b[3"));
		log.RecordSize(40, 10);
		log.Append(Bytes("1mrepaint"));
		byte[] split = Bytes("é");
		log.Append(split[..1]);
		log.RecordSize(44, 12);
		log.Append([.. split[1..], .. Bytes("next")]);

		Assert.Equal(["80x24:\x1b[31m", "40x10:repaint\xc3\xa9", "44x12:next"], [.. log.BuildReplay()!.Select(segment =>
			$"{segment.Columns}x{segment.Rows}:{Encoding.Latin1.GetString(segment.Bytes)}")]);
	}

	[Fact]
	public void ChildOutputCannotForgeASize() {
		using var log = new ScrollbackLog(LogPath, 4096);
		log.MarkBoundary(80, 24);
		log.Append(Bytes("\x1b[8;99999999;99999999t"));

		Assert.Equal(["80x24:\x1b[8;99999999;99999999t"], Segments(log));
	}

	[Fact]
	public void TheSizeInForceSurvivesTrimmingAndClearing() {
		using var log = new ScrollbackLog(LogPath, 32);
		log.MarkBoundary(80, 24);
		log.RecordSize(44, 12);
		log.Append(Bytes(new string('a', 64) + "\nkept\x1b["));
		log.RecordSize(52, 15);
		Assert.Equal(["44x12:kept\x1b["], Segments(log));

		log.Clear();
		log.Append(Bytes("31mafter"));
		Assert.Equal(["44x12:31m", "52x15:after"], Segments(log));
	}

	[Fact]
	public void Reopen_TreatsPriorContentAsFaded() {
		using (var first = new ScrollbackLog(LogPath, 4096)) {
			first.MarkBoundary(80, 24);
			first.Append(Bytes("from-previous-boot\r\n"));
		}

		// A fresh log over the same path starts its boundary at the existing length,
		// so prior content is faded until the next MarkBoundary.
		using var reopened = new ScrollbackLog(LogPath, 4096);
		reopened.MarkBoundary(80, 24);
		string replay = Text(reopened.BuildReplay());

		Assert.Contains("from-previous-boot", replay);
		Assert.Contains("[90m", replay);      // faded
		Assert.Contains("session resumed", replay);
	}

	[Fact]
	public void UnwritablePath_DisablesLog_WithoutThrowing() {
		// Parent path is a FILE, so creating it as a directory fails and the log disables itself.
		string bad = Path.Combine(_dir.WriteFile("afile", "x"), "shell.log");

		using var log = new ScrollbackLog(bad, 4096);
		log.MarkBoundary(80, 24);
		log.Append(Bytes("nothing"));

		Assert.Null(log.BuildReplay());
	}
}
