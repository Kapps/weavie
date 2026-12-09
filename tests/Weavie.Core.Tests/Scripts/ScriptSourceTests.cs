using System.Text.Json;
using Weavie.Core.Configuration;
using Weavie.Scripts;
using Xunit;

namespace Weavie.Core.Tests.Scripts;

[Collection("Settings")]
public sealed class ScriptSourceTests {
	[Fact]
	public async Task TicksShareVersionsAndPruneThemWithRunsWhileTheBaselineSurvivesReload() {
		await using var fixture = new ScriptFixture();
		using var limit = JsonDocument.Parse("2");
		fixture.Settings.Set(ScriptSettings.KeptRuns, limit.RootElement);
		var scripts = await fixture.OpenAsync();
		string root = Path.GetDirectoryName(fixture.StorePath)!;
		string entry = Path.Combine(root, "watch file.py");
		string archive = Path.Combine(fixture.WorkspaceDirectory, "script-sources");
		File.WriteAllText(entry, "baseline");
		string launcher = "python3 -I \"watch file.py\"";
		var script = await scripts.ArmAsync(new("watch", "Watch a deploy", launcher, 60, 30), CancellationToken.None);
		string baseline = script.Source!.Armed.Version!;
		var first = await fixture.Process.NextAsync();
		Assert.Equal((root, launcher), (first.Launch.WorkingDirectory, first.Launch.Script));
		Assert.Equal(baseline, fixture.Script("watch").Runs[^1].Source!.Version);
		Assert.Single(Directory.GetFiles(archive));
		first.End(0);

		async Task<ScriptCapture> Tick() {
			await Wait.UntilAsync(() => fixture.Script("watch").State == ScriptState.Armed);
			fixture.Time.Advance(TimeSpan.FromMinutes(1));
			var process = await fixture.Process.NextAsync();
			process.End(0);
			return fixture.Script("watch").Runs[^1].Source!;
		}

		File.WriteAllText(entry, "changed");
		var second = await Tick();
		Assert.NotEqual(baseline, second.Version);
		string changedBlob = Path.Combine(archive, second.Version!);
		File.SetLastWriteTimeUtc(changedBlob, DateTime.UnixEpoch.AddDays(1));
		var lastWrite = File.GetLastWriteTimeUtc(changedBlob);
		Assert.Equal(second, await Tick());
		Assert.Equal(lastWrite, File.GetLastWriteTimeUtc(changedBlob));
		Assert.Equal(2, Directory.GetFiles(archive).Length);
		Assert.Equal("baseline", scripts.ReadSource(script.Id, baseline));
		Assert.Equal("changed", scripts.ReadSource(script.Id, second.Version!));

		await Wait.UntilAsync(() => fixture.Script("watch").State == ScriptState.Armed);
		scripts = await fixture.OpenAsync();
		Assert.Equal(second, fixture.Script("watch").Runs[^1].Source);
		File.Delete(entry);
		Assert.NotNull((await Tick()).Error);
		File.WriteAllText(entry, "baseline");
		Assert.Equal(baseline, (await Tick()).Version);
		Assert.Single(Directory.GetFiles(archive));
		Assert.Throws<ScriptException>(() => scripts.ReadSource(script.Id, second.Version!));
		Assert.Equal("baseline", scripts.ReadSource(script.Id, baseline));
		await scripts.EndAllAsync("test", CancellationToken.None);
		Assert.Empty(Directory.GetFiles(archive));
	}

	[Fact]
	public async Task AWorkspaceLinkRedirectedOutsideAtRunStartCannotReplaceItsSavedSource() {
		await using var fixture = new ScriptFixture();
		using var outside = new TempDirectory("weavie-outside-script");
		string root = Path.GetDirectoryName(fixture.StorePath)!;
		string inside = Directory.CreateDirectory(Path.Combine(root, "inside")).FullName;
		File.WriteAllText(Path.Combine(inside, "watch.py"), "inside");
		File.WriteAllText(outside.Combine("watch.py"), "outside");
		string link = Path.Combine(root, "entry");
		Directory.CreateSymbolicLink(link, inside);

		var scripts = await fixture.OpenAsync();
		var script = await scripts.ArmAsync(new("watch", "Watch", "python entry/watch.py", 60, 30), CancellationToken.None);
		var first = await fixture.Process.NextAsync();
		first.End(0);
		await Wait.UntilAsync(() => fixture.Script("watch").State == ScriptState.Armed);
		Directory.Delete(link);
		Directory.CreateSymbolicLink(link, outside.Path);
		fixture.Time.Advance(TimeSpan.FromMinutes(1));
		await fixture.Process.NextAsync();
		Assert.Contains("inside", fixture.Script("watch").Runs[^1].Source!.Error, StringComparison.Ordinal);
		Assert.Equal("inside", scripts.ReadSource(script.Id, script.Source!.Armed.Version!));
		Assert.Single(Directory.GetFiles(Path.Combine(fixture.WorkspaceDirectory, "script-sources")));
	}

	[Fact]
	public async Task MissingBaselineStaysUnavailableWhenALaterRunCanReadTheFile() {
		await using var fixture = new ScriptFixture();
		var scripts = await fixture.OpenAsync();
		var script = await scripts.ArmAsync(new("watch", "Watch", "node watch.mjs", 60, 30), CancellationToken.None);
		Assert.NotNull(script.Source!.Armed.Error);
		var first = await fixture.Process.NextAsync();
		Assert.NotNull(fixture.Script("watch").Runs[^1].Source!.Error);
		first.End(0);
		await Wait.UntilAsync(() => fixture.Script("watch").State == ScriptState.Armed);

		File.WriteAllText(Path.Combine(Path.GetDirectoryName(fixture.StorePath)!, "watch.mjs"), "ok");
		fixture.Time.Advance(TimeSpan.FromMinutes(1));
		await fixture.Process.NextAsync();
		Assert.Equal("ok", scripts.ReadSource(script.Id, fixture.Script("watch").Runs[^1].Source!.Version!));
		Assert.Null(fixture.Script("watch").Source!.Armed.Version);
	}
}
