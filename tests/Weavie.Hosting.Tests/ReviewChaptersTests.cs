using System.Text.Json;
using Weavie.Core.Commands;
using Weavie.Core.Configuration;
using Weavie.Core.Inference;
using Weavie.Core.Review.Chapters;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>A git review's order and chapter plan, end to end through the host. See docs/specs/review-chapters.md.</summary>
[Collection(TestCollections.HostIntegration)]
public sealed class ReviewChaptersTests {
	[Fact]
	public async Task SwitchingToChapters_MakesThePlanOnTheSessionsOwnAgent_AndPublishesIt() {
		var inference = new ChapterStub();
		inference.Answers.Enqueue(Plan([2], [1]));
		await using var host = await OpenAsync(inference);

		await SetOrderAsync(host, "chapters");
		await Wait.UntilAsync(() => Chapters(host) is { } state && state.GetProperty("plan").ValueKind == JsonValueKind.Object);

		var state = Chapters(host)!.Value;
		Assert.Equal(("chapters", "idle", ""), (Text(state, "order"), Text(state, "run"), Text(state, "failure")));
		Assert.Equal(
			[["readme.txt"], ["notes.txt"]],
			state.GetProperty("plan").GetProperty("chapters").EnumerateArray()
				.Select(chapter => chapter.GetProperty("files").EnumerateArray().Select(file => Path.GetFileName(file.GetString()!)).ToArray()));
		var query = Assert.Single(inference.Queries);
		var agent = Assert.IsType<InferenceAgent.Session>(query.Owner.Agent);
		Assert.Equal(host.SelectedSession.Agent.Provider.Id, agent.ProviderId);
		Assert.Equal(InferenceModelCategory.Session, query.Category);
		Assert.Equal(InferenceInvocationOrigin.UserInitiated, query.Origin);
		Assert.Contains("===== file 1: notes.txt", query.Prompt, StringComparison.Ordinal);
	}

	[Fact]
	public async Task AFileThatJoins_IsPlacedIntoTheSavedPlan_AndAStartedReviewShowsItsMaking() {
		var inference = new ChapterStub { Hold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
		inference.Answers.Enqueue(Plan([1, 2]));
		await using var host = await OpenAsync(inference);

		await SetOrderAsync(host, "chapters");
		await Wait.UntilAsync(() => Chapters(host) is { } state && Text(state, "run") == "making");
		Assert.True(Chapters(host)!.Value.GetProperty("startedAtMs").GetInt64() > 0);
		inference.Hold.SetResult();
		await Wait.UntilAsync(() => host.SelectedSession.Changes.Chapters?.Plan is not null);

		inference.Hold = null;
		inference.Answers.Enqueue(new ChapterPlacementAnswer { Placed = [new PlacedFileAnswer { File = 1, Chapter = 1 }], NewChapters = [] });
		File.WriteAllText(Path.Combine(host.RepoRoot, "later.txt"), "later\nagain\n");

		await Wait.UntilAsync(() => host.SelectedSession.Changes.Chapters!.Plan!.Chapters[0].Files.Count == 3);
		Assert.Equal(InferenceInvocationOrigin.Automatic, inference.Queries[1].Origin);
		Assert.EndsWith("later.txt", host.SelectedSession.Changes.Chapters!.Plan!.Chapters[0].Files[2], StringComparison.Ordinal);
	}

	[Fact]
	public async Task StopAndAFailure_LeaveTheReviewOnFiles_AndOnlyTheFailureSaysWhy() {
		var inference = new ChapterStub { Hold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
		await using var host = await OpenAsync(inference);

		await SetOrderAsync(host, "chapter");
		await Wait.UntilAsync(() => Chapters(host) is { } state && Text(state, "run") == "making");
		Assert.True((await host.SelectedSession.Commands.InvokeAsync(CoreCommands.ReviewStopChapters, "{}", CancellationToken.None)).Ok);
		await Wait.UntilAsync(() => Chapters(host) is { } state && (Text(state, "order"), Text(state, "run")) == ("files", "idle"));
		Assert.Equal("", Text(Chapters(host)!.Value, "failure"));

		inference.Hold = null;
		inference.Answers.Enqueue(Plan([1]));
		Assert.True((await host.SelectedSession.Commands.InvokeAsync(CoreCommands.ReviewRebuildChapters, "{}", CancellationToken.None)).Ok);
		await Wait.UntilAsync(() => Chapters(host) is { } state && Text(state, "failure").Length > 0);
		Assert.Contains("unplaced", Text(Chapters(host)!.Value, "failure"), StringComparison.Ordinal);
		Assert.Equal("files", Text(Chapters(host)!.Value, "order"));
	}

	[Fact]
	public async Task AReviewOpensInTheSettingsOrder_AsAnAutomaticQuery() {
		var inference = new ChapterStub();
		inference.Answers.Enqueue(Plan([1, 2]));
		await using var host = await OpenAsync(inference, settings =>
			settings.Set(CoreSettings.ReviewOrder, JsonSerializer.SerializeToElement("chapters")));

		await Wait.UntilAsync(() => host.SelectedSession.Changes.Chapters?.Plan is not null);

		Assert.Equal(ReviewOrder.Chapters, host.SelectedSession.Changes.Chapters!.Order);
		Assert.Equal(InferenceInvocationOrigin.Automatic, Assert.Single(inference.Queries).Origin);
	}

	private static Task<TestHost> OpenAsync(ChapterStub inference) => OpenAsync(inference, _ => { });

	private static async Task<TestHost> OpenAsync(ChapterStub inference, Action<SettingsStore> configure) {
		var host = await TestHost.StartAsync(repo => {
			File.WriteAllText(Path.Combine(repo, "notes.txt"), "notes\n");
			File.WriteAllText(Path.Combine(repo, "readme.txt"), "hello\n");
			File.WriteAllText(Path.Combine(repo, "later.txt"), "later\n");
			TempGitRepo.Run(repo, "add", "-A");
			TempGitRepo.Run(repo, "commit", "-q", "-m", "notes");
		}, settings => {
			configure(settings);
			return inference;
		});
		File.WriteAllText(Path.Combine(host.RepoRoot, "notes.txt"), "notes\nmore\n");
		File.WriteAllText(Path.Combine(host.RepoRoot, "readme.txt"), "hello\nworld\n");
		await host.SessionRequestAsync<JsonElement>(host.SelectedSession, "review", "diffAgainst", new { reference = "HEAD" });
		await Wait.UntilAsync(() => host.SelectedSession.Changes.TurnChanges().Count == 2);
		return host;
	}

	private static Task<JsonElement> SetOrderAsync(TestHost host, string order) =>
		host.SessionRequestAsync<JsonElement>(host.SelectedSession, "review", "setOrder", new { order });

	private static JsonElement? Chapters(TestHost host) => host.Bridge.LastEvent(host.SelectedSession.Address, "review", "chapters");

	private static string Text(JsonElement state, string name) => state.GetProperty(name).GetString()!;

	private static ChapterPlanAnswer Plan(params int[][] chapters) => new() {
		Chapters = [.. chapters.Select((files, index) => new ChapterAnswer { Title = $"Chapter {index + 1}", Files = files, Brief = "", Concepts = [] })],
	};

	private sealed record Query(InferenceOwner Owner, InferenceModelCategory Category, InferenceInvocationOrigin Origin, string Prompt);

	// Answers each query with the next queued value; an empty queue is a disabled inference rail.
	private sealed class ChapterStub : IInferenceService {
		public Queue<object> Answers { get; } = [];
		public List<Query> Queries { get; } = [];
		public TaskCompletionSource? Hold { get; set; }

		public async Task<InferenceResult<TResponse>> QueryAsync<TResponse>(
			InferenceOwner owner,
			InferenceModelCategory category,
			InferenceInput input,
			InferenceResponseType<TResponse> responseType,
			InferenceQueryOptions options,
			CancellationToken ct) {
			Queries.Add(new(owner, category, options.Origin, input.Prompt));
			if (Hold is { } hold) await hold.Task.WaitAsync(ct);
			return Answers.TryDequeue(out object? next) && next is TResponse answer
				? new InferenceSuccess<TResponse> { Value = answer, Receipt = new() { ProviderId = "test", ModelId = "", Duration = TimeSpan.Zero } }
				: new InferenceFailure<TResponse> { Kind = InferenceFailureKind.Disabled, Detail = "Inference is disabled." };
		}
	}
}
