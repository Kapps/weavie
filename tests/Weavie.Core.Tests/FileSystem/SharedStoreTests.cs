using Weavie.Core.Corrections;
using Weavie.Core.Editor;
using Weavie.Core.FileSystem;
using Weavie.Core.Remote;
using Weavie.Core.Sessions;
using Weavie.Core.Suggestions;
using Weavie.Core.Workflows;
using Weavie.Core.Worktrees;
using Weavie.TestSupport;
using Weavie.Workflows;
using Xunit;

namespace Weavie.Core.Tests;

/// <summary>Two stores over one file stand for the workers of two workspaces on one machine.</summary>
public sealed class SharedStoreTests : IDisposable {
	private readonly TempDirectory _root = new("weavie-shared-store");

	public void Dispose() => _root.Dispose();

	[Fact]
	public void EachWorkerKeepsWhatTheOthersSaved() {
		string file = _root.Combine("claude-sessions.json");
		var one = new ClaudeSessionStore(new LocalFileSystem(), file);
		var two = new ClaudeSessionStore(new LocalFileSystem(), file);

		one.Adopt("/work/one", "a");
		two.Adopt("/work/two", "b");
		one.Adopt("/work/one", "c");

		Assert.Equal("b", one.Tracked("/work/two"));
		Assert.Equal("c", two.Tracked("/work/one"));
	}

	[Fact]
	public async Task SavesAtTheSameMomentAreAllKept() {
		string file = _root.Combine("remote-agents.json");
		var stores = Enumerable.Range(0, 4).Select(_ => new RemoteAgentStore(new LocalFileSystem(), file)).ToArray();

		await Task.WhenAll(stores.Select((store, index) => Task.Run(() => {
			for (int i = 0; i < 10; i++) store.Add(new RemoteAgent($"{index}-{i}", "https://machine.test", "token"));
		})));

		Assert.Equal(40, stores[0].Agents.Count);
	}

	[Fact]
	public void TwoWorkspacesWithSessionsInOneRepoKeepEachOthersRecords() {
		var files = new LocalFileSystem();
		var (one, two) = Two(path => new WorktreeRegistry(files, path));
		one.Add(Worktree("one"));
		two.Add(Worktree("two"));
		one.SyncBranches([("/work/two", "renamed")]);
		two.Remove("/work/one");
		Assert.Equal("renamed", Assert.Single(one.Items).Branch);
		Assert.Null(one.FindByPath("/work/one"));
		Assert.NotNull(two.FindByBranch("renamed"));

		var (recent, otherRecent) = Two(path => new RecentFilesStore(files, path));
		recent.Record("a.cs", 1);
		otherRecent.Record("b.cs", 2);
		Assert.Equal(["b.cs", "a.cs"], recent.Top(5, 2));

		var (dismissed, otherDismissed) = Two(path => new SuggestionDismissals(files, path));
		dismissed.Add("first");
		otherDismissed.Add("second");
		Assert.True(dismissed.IsDismissed("second"));
		Assert.True(otherDismissed.IsDismissed("first"));

		var (corrections, otherCorrections) = Two(path => new CorrectionCorpus(files, path));
		corrections.Append(Correction("first"));
		otherCorrections.Append(Correction("second"));
		Assert.Equal(2, corrections.Count);
		Assert.Equal(["first", "second"], otherCorrections.Take().Select(record => record.Prompt));
		Assert.Empty(corrections.ReadAll());
	}

	[Fact]
	public void AChangeIsRefusedWhileWhatTheOthersSavedCantBeRead() {
		string file = _root.Combine("claude-sessions.json");
		var one = new ClaudeSessionStore(new LocalFileSystem(), file);
		var two = new ClaudeSessionStore(new LocalFileSystem(), file);
		one.Adopt("/work/one", "a");
		two.Adopt("/work/two", "b");

		using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
			Assert.Throws<IOException>(() => one.Adopt("/work/one", "c"));
			Assert.Equal("a", one.Tracked("/work/one"));
		}

		one.Adopt("/work/one", "c");
		Assert.Equal("b", one.Tracked("/work/two"));
	}

	private (TStore One, TStore Two) Two<TStore>(Func<string, TStore> open) {
		string file = _root.Combine(typeof(TStore).Name);
		return (open(file), open(file));
	}

	private static WorktreeRecord Worktree(string branch) => new() {
		Branch = branch,
		Path = $"/work/{branch}",
		CreatedAtUtc = DateTimeOffset.UnixEpoch,
		AgentProviderId = "claude",
	};

	private static CorrectionRecord Correction(string prompt) =>
		new() { Prompt = prompt, Files = [new CorrectionFile { Path = "a.cs", Delta = "-a\n+b" }] };

	[Fact]
	public void ARoleReviewedBeforeAnotherWorkerChangedItIsNotSavedOverIt() {
		string file = _root.Combine("workflow-roles.json");
		var one = new WorkflowRoleStore(new LocalFileSystem(), file);
		var two = new WorkflowRoleStore(new LocalFileSystem(), file);
		long reviewed = one.Snapshot("claude").Revision;

		two.Set("claude", new Dictionary<string, WorkflowRoleAgent> { ["reviewer"] = new("claude", "opus", new Dictionary<string, string>()) });

		Assert.Throws<WorkflowException>(() => one.SetStart("claude", reviewed, "reviewer", new(null, new Dictionary<string, Weavie.Core.Agents.AgentControlDefault>())));
		Assert.NotNull(one.Find("claude", "reviewer"));
	}
}
