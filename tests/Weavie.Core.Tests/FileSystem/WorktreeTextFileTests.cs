using Weavie.Core.FileSystem;
using Xunit;

namespace Weavie.Core.Tests.FileSystem;

public sealed class WorktreeTextFileTests {
	[Theory]
	[InlineData(2, 3, "b\nc")]
	[InlineData(-4, 2, "a\nb")]
	[InlineData(3, 99, "c\nd")]
	[InlineData(9, 12, "")]
	public void Span_returns_the_lines_the_file_has(int from, int to, string expected) =>
		Assert.Equal(expected, new WorktreeTextFile("letters.txt", "a\nb\nc\nd").Span(from, to));
}
