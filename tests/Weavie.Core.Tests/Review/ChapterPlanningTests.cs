using Weavie.Core.Review.Chapters;
using Xunit;

namespace Weavie.Core.Tests.Review;

/// <summary>A chapter plan's prompt and checks; see docs/specs/review-chapters.md.</summary>
public sealed class ChapterPlanningTests {
	private static readonly string[] Paths = ["/w/a.cs", "/w/b.cs", "/w/c.cs"];

	private static ChapterAnswer Chapter(string title, int[] files, params ConceptAnswer[] concepts) =>
		new() { Title = title, Files = files, Brief = title + " brief", Concepts = concepts };

	private static ConceptAnswer Concept(string name, int from) => new() { Name = name, What = name + " is", From = from };

	private static ChapterPlanAnswer Answer(params ChapterAnswer[] chapters) => new() { Chapters = chapters };

	[Fact]
	public void Accept_TurnsFileNumbersIntoPathsInTheAnswersOrder() {
		var plan = ChapterPlanning.Accept(Answer(Chapter("Base", [2]), Chapter("Uses it", [3, 1])), Paths, out string refusal);

		Assert.Equal("", refusal);
		Assert.Equal([1, 2], plan!.Chapters.Select(chapter => chapter.Id));
		Assert.Equal(["/w/b.cs"], plan.Chapters[0].Files);
		Assert.Equal(["/w/c.cs", "/w/a.cs"], plan.Chapters[1].Files);
	}

	[Theory]
	[InlineData(new[] { 1, 2 }, new[] { 2, 3 }, "more than once")]
	[InlineData(new[] { 1 }, new[] { 2 }, "unplaced")]
	[InlineData(new[] { 1, 2 }, new[] { 3, 4 }, "numbered 1 to 3")]
	[InlineData(new[] { 0, 1 }, new[] { 2, 3 }, "numbered 1 to 3")]
	public void Accept_RefusesAPlanThatMissesRepeatsOrInventsAFile(int[] first, int[] second, string says) {
		var plan = ChapterPlanning.Accept(Answer(Chapter("One", first), Chapter("Two", second)), Paths, out string refusal);

		Assert.Null(plan);
		Assert.Contains(says, refusal, StringComparison.Ordinal);
	}

	[Fact]
	public void Accept_KeepsAConceptWhoseSourceIsNotAnEarlierChapter_WithNoSource() {
		var plan = ChapterPlanning.Accept(
			Answer(
				Chapter("One", [1], Concept("self", 1), Concept("old", 0)),
				Chapter("Two", [2, 3], Concept("earlier", 1), Concept("later", 3), Concept("missing", 9))),
			Paths,
			out _);

		Assert.Equal([0, 0], plan!.Chapters[0].Concepts.Select(concept => concept.From));
		Assert.Equal([1, 0, 0], plan.Chapters[1].Concepts.Select(concept => concept.From));
	}

	[Fact]
	public void Place_AddsNewFilesAndChapters_AndMovesNothingAlreadyPlaced() {
		var plan = ChapterPlanning.Accept(Answer(Chapter("Base", [2]), Chapter("Uses it", [3, 1])), Paths, out _)!;
		string[] added = ["/w/d.cs", "/w/e.cs", "/w/f.cs"];

		var placed = ChapterPlanning.Place(
			plan,
			new ChapterPlacementAnswer {
				Placed = [new PlacedFileAnswer { File = 2, Chapter = 1 }],
				NewChapters = [
					new NewChapterAnswer { After = 1, Chapter = Chapter("Between", [1], Concept("base", 1), Concept("later", 2)) },
					new NewChapterAnswer { After = 0, Chapter = Chapter("First", [3]) },
				],
			},
			added,
			out string refusal)!;

		Assert.Equal("", refusal);
		Assert.Equal(["First", "Base", "Between", "Uses it"], placed.Chapters.Select(chapter => chapter.Title));
		Assert.Equal([3, 1, 4, 2], placed.Chapters.Select(chapter => chapter.Id));
		Assert.Equal(["/w/b.cs", "/w/e.cs"], placed.Chapters[1].Files);
		Assert.Equal(["/w/c.cs", "/w/a.cs"], placed.Chapters[3].Files);
		// A new chapter's concept names the chapter before it by id; one after it has no source.
		Assert.Equal([1, 0], placed.Chapters[2].Concepts.Select(concept => concept.From));
		Assert.Empty(ChapterPlanning.Unplaced(placed, [.. Paths, .. added]));
	}

	[Fact]
	public void Place_RefusesAnAnswerThatLeavesAFileOutOrNamesAChapterThePlanLacks() {
		var plan = ChapterPlanning.Accept(Answer(Chapter("All", [1, 2, 3])), Paths, out _)!;
		static ChapterPlacementAnswer Placement(int file, int chapter) =>
			new() { Placed = [new PlacedFileAnswer { File = file, Chapter = chapter }], NewChapters = [] };

		Assert.Null(ChapterPlanning.Place(plan, Placement(1, 1), ["/w/d.cs", "/w/e.cs"], out string unplaced));
		Assert.Contains("unplaced", unplaced, StringComparison.Ordinal);
		Assert.Null(ChapterPlanning.Place(plan, Placement(1, 2), ["/w/d.cs"], out string unknown));
		Assert.Contains("does not have", unknown, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("{\"chapters\":[{\"title\":null,\"files\":[1],\"brief\":\"\",\"concepts\":[]}]}")]
	[InlineData("{\"chapters\":[{\"title\":\"t\",\"files\":null,\"brief\":\"\",\"concepts\":[]}]}")]
	[InlineData("{\"chapters\":[{\"title\":\"t\",\"files\":[1],\"brief\":\"\",\"concepts\":[{\"name\":null,\"what\":\"w\",\"from\":0}]}]}")]
	[InlineData("{\"chapters\":[{\"title\":\"t\",\"files\":[1],\"brief\":\"\",\"concepts\":[],\"extra\":1}]}")]
	public void AnAnswerWithANullOrAnUnknownMember_DoesNotDecode(string answer) {
		Assert.Throws<System.Text.Json.JsonException>(() =>
			System.Text.Json.JsonSerializer.Deserialize(answer, ChapterPlanning.PlanType.TypeInfo));
	}

	[Theory]
	[InlineData("{\"chapters\":[null]}")]
	[InlineData("{\"chapters\":[{\"title\":\"t\",\"files\":[1,2,3],\"brief\":\"\",\"concepts\":[null]}]}")]
	public void Accept_RefusesAnAnswerWithAnEmptyChapterOrConcept(string answer) {
		var decoded = System.Text.Json.JsonSerializer.Deserialize(answer, ChapterPlanning.PlanType.TypeInfo)!;

		Assert.Null(ChapterPlanning.Accept(decoded, Paths, out string refusal));
		Assert.Contains("empty entry", refusal, StringComparison.Ordinal);
	}

	[Fact]
	public void Unplaced_IsWhatThePlanDoesNotHold_InTheListedOrder() {
		var plan = ChapterPlanning.Accept(Answer(Chapter("All", [1, 2, 3])), Paths, out _)!;

		Assert.Equal(["/w/z.cs", "/w/d.cs"], ChapterPlanning.Unplaced(plan, ["/w/z.cs", "/w/a.cs", "/w/d.cs"]));
	}

	[Fact]
	public void PlanPrompt_NumbersFilesFromOne_AndCutsTheDescriptionOnAWholeCharacter() {
		string description = new string('a', ChapterPlanning.DescriptionBytes - 1) + "é tail";

		string prompt = ChapterPlanning.PlanPrompt(
			"Add consent",
			description,
			[new("/w/a.cs", "src/a.cs", "@@ -1,1 +1,1 @@\n-x\n+y"), new("/w/b.cs", "src/b.cs", "@@ -0,0 +1,1 @@\n+z")]);

		Assert.Contains("Title: Add consent", prompt, StringComparison.Ordinal);
		Assert.Contains("===== file 1: src/a.cs\n@@ -1,1 +1,1 @@\n-x\n+y", prompt, StringComparison.Ordinal);
		Assert.Contains("===== file 2: src/b.cs", prompt, StringComparison.Ordinal);
		Assert.Contains(new string('a', ChapterPlanning.DescriptionBytes - 1) + "\n", prompt, StringComparison.Ordinal);
		Assert.DoesNotContain("tail", prompt, StringComparison.Ordinal);
		Assert.DoesNotContain("/w/a.cs", prompt, StringComparison.Ordinal);
	}

	[Fact]
	public void PlacementPrompt_ListsTheSavedChaptersByNumber_AndNumbersOnlyTheNewFiles() {
		var plan = ChapterPlanning.Accept(Answer(Chapter("Base", [2]), Chapter("Uses it", [3, 1])), Paths, out _)!;

		string prompt = ChapterPlanning.PlacementPrompt(
			plan, path => path[3..], [new("/w/d.cs", "d.cs", "@@ -0,0 +1,1 @@\n+new")]);

		Assert.Contains("1. Base\n   - b.cs\n2. Uses it\n   - c.cs\n   - a.cs", prompt, StringComparison.Ordinal);
		Assert.Contains("===== file 1: d.cs", prompt, StringComparison.Ordinal);
		Assert.DoesNotContain("file 2:", prompt, StringComparison.Ordinal);
	}
}
