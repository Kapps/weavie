using Weavie.Core.Sessions;
using Xunit;

namespace Weavie.Core.Tests;

/// <summary>Exercises <see cref="SessionName"/>.</summary>
public sealed class SessionNameTests {
	[Theory]
	[InlineData("feature/review-front-door", "review front door")]
	[InlineData("main", "main")]
	[InlineData("kapps/a/c-d", "c d")]
	[InlineData("fix/snake_case--name", "snake case name")]
	[InlineData("bug/trailing/", "trailing")]
	[InlineData("-", "-")]
	public void ReadsTheBranchLeaf(string label, string title) =>
		Assert.Equal(title, SessionName.Title(label));

	[Theory]
	[InlineData("Front door", "Front door")]
	[InlineData("  Front\n door\t", "Front door")]
	[InlineData("feature/review-front-door", "feature/review-front-door")]
	[InlineData("review front door", null)]
	[InlineData(" ", null)]
	[InlineData("", null)]
	public void KeepsANameOnlyWhenItSaysMoreThanTheBranch(string typed, string? kept) =>
		Assert.Equal(kept, SessionName.Given(typed, "feature/review-front-door"));
}
