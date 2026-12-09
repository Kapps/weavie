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
