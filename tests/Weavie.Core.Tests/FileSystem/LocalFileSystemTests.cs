using Weavie.Core.FileSystem;
using Xunit;

namespace Weavie.Core.Tests.FileSystem;

public sealed class LocalFileSystemTests {
	[Theory]
	[InlineData(0, 0)]
	[InlineData(8191, 255)]
	public void CapturingTextStopsReadingWhereBinaryContentIsDetected(int offset, byte invalid) {
		byte[] input = new byte[64 * 1024];
		Array.Fill(input, (byte)'a');
		input[offset] = invalid;
		using var stream = new MemoryStream(input);

		Assert.Null(TextFileReader.ReadTextBytes(stream));
		Assert.InRange(stream.Position, offset + 1L, offset + 4096L);
	}

	[Fact]
	public void CountingLinesStopsAtTheFirstBinaryChunk() {
		using var stream = new MemoryStream(new byte[64 * 1024]);

		Assert.Equal(0, TextFileReader.CountLines(stream));
		Assert.InRange(stream.Position, 1L, 4096L);
	}

	[Fact]
	public void CountingTextLinesPreservesTerminatorAndBufferBoundaries() {
		using var empty = new MemoryStream();
		Assert.Equal(0, TextFileReader.CountLines(empty));

		string text = new string('x', 4095) + "\r\n\r\n漢\rnext\nlast";
		using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));
		Assert.Equal(5, TextFileReader.CountLines(stream));
	}

	[Fact]
	public void TryReadAllText_DistinguishesUtf8TextFromBinary() {
		using var root = new TempDirectory("weavie-filesystem-test");
		string path = root.Combine("file");
		var fileSystem = new LocalFileSystem();
		File.WriteAllText(path, "héllo 🌍\n");

		Assert.True(fileSystem.TryReadAllText(path, out string text));
		Assert.Equal("héllo 🌍\n", text);

		File.WriteAllBytes(path, [0x50, 0x4b, 0x00, 0xff]);
		Assert.False(fileSystem.TryReadAllText(path, out text));
		Assert.Equal(string.Empty, text);
	}
}
