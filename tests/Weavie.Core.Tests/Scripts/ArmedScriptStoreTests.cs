using Weavie.Core.FileSystem;
using Weavie.Core.Scripts;
using Weavie.Scripts;
using Xunit;

namespace Weavie.Core.Tests.Scripts;

public sealed class ArmedScriptStoreTests : IDisposable {
	private readonly TempDirectory _dir = new("weavie-script-store-tests");

	private string StorePath => _dir.Combine("armed-scripts.json");

	public void Dispose() => _dir.Dispose();

	[Fact]
	public void RunOutputIsSavedApartFromTheDocument_AndRestoredOnLoad() {
		new ArmedScriptStore(new LocalFileSystem(), StorePath).Save(Document(Run(1, "first output")));

		Assert.DoesNotContain("first output", File.ReadAllText(StorePath), StringComparison.Ordinal);
		var loaded = new ArmedScriptStore(new LocalFileSystem(), StorePath).Document;
		Assert.Equal("first output", Assert.Single(Assert.Single(loaded.Scripts).Runs).Output);
	}

	[Fact]
	public void ARunNoLongerKept_HasItsOutputDeleted() {
		var store = new ArmedScriptStore(new LocalFileSystem(), StorePath);
		store.Save(Document(Run(1, "old")));
		store.Save(Document(Run(1, "old"), Run(2, "new")));
		Assert.Equal(2, Directory.GetFiles(ArmedScriptStore.RunsDirectory(StorePath)).Length);

		store.Save(Document(Run(2, "new")));

		Assert.Equal("new", File.ReadAllText(Assert.Single(Directory.GetFiles(ArmedScriptStore.RunsDirectory(StorePath)))));
	}

	private static ArmedScriptsDocument Document(params ScriptRun[] runs) => new([new ArmedScript {
		Id = "s1", Name = "poll", Description = "polls", Script = "true", IntervalSeconds = 60, TimeLimitSeconds = 30, ArmedTurn = 1,
		State = ScriptState.Armed, Failure = null, NextRun = null, Runs = runs,
	}], []);

	private static ScriptRun Run(int second, string output) => new() {
		Started = DateTimeOffset.UnixEpoch.AddSeconds(second),
		Ended = DateTimeOffset.UnixEpoch.AddSeconds(second + 1),
		ExitCode = 0,
		Outcome = ScriptRunOutcome.Succeeded,
		Output = output,
		DroppedBytes = 0,
		Calls = [],
		Wakes = [],
	};
}
