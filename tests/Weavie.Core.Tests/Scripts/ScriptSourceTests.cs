using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Weavie.Core.Configuration;
using Weavie.Core.FileSystem;
using Weavie.Core.Scripts;
using Weavie.Scripts;
using Xunit;

namespace Weavie.Core.Tests.Scripts;

[Collection("Settings")]
public sealed class ScriptSourceTests {
	// Flake 2026-12-10T02:29Z, https://github.com/Kapps/weavie/actions/runs/48456354887/job/148845304838: a tick timed out
	// because the runner published Armed before creating its next-tick timer; the runner now creates the timer first.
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
	public void ContainmentFollowsTheOpenFileEvenWhenItsNameNowResolvesInside() {
		using var root = new TempDirectory("weavie-script-handle");
		using var other = new TempDirectory("weavie-script-other");
		string source = root.Combine("watch.py");
		File.WriteAllText(other.Combine("watch.py"), "other");
		File.CreateSymbolicLink(source, other.Combine("watch.py"));
		using var opened = File.OpenHandle(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
		File.Delete(source);
		File.WriteAllText(source, "workspace");
		Assert.Throws<IOException>(() => WorkspaceRegularFile.RequireRegularFileInside(root.Path, source, opened));
		Assert.Equal("workspace"u8.ToArray(), WorkspaceRegularFile.ReadTextBytes(root.Path, source)!.Value.ToArray());
	}

	[Fact]
	public void EncodingChangesProduceDistinctPrivateBlobsWithTheOriginalBytes() {
		using var root = new TempDirectory("weavie-script-encoding");
		string folder = root.Combine("script-sources");
		var archive = new ScriptSourceArchive(root.Path, folder);
		const string path = "watch.py";
		string text = new string(' ', 4095) + "🌍";
		foreach (var encoding in new Encoding[] { new UTF8Encoding(false), Encoding.UTF8, Encoding.Unicode }) {
			byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];
			File.WriteAllBytes(root.Combine(path), bytes);
			string version = Convert.ToHexStringLower(SHA256.HashData(bytes));
			Assert.Equal(new ScriptCapture(version, null), archive.Capture(path));
			string blob = Path.Combine(folder, version);
			Assert.Equal(bytes, File.ReadAllBytes(blob));
			Assert.Equal(text, archive.Read(version));
			if (!OperatingSystem.IsWindows()) {
				var owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
				Assert.Equal(owner, File.GetUnixFileMode(blob));
				Assert.Equal(owner | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));
			}
		}
		File.WriteAllBytes(root.Combine(path), [0, 1, 0, 2]);
		Assert.Null(archive.Capture(path).Version);
		Assert.Equal(3, Directory.GetFiles(folder).Length);
	}

	[Fact]
	public void RejectingABinaryLauncherDoesNotAllocateItsFullLength() {
		using var root = new TempDirectory("weavie-script-binary");
		string folder = root.Combine("script-sources");
		var archive = new ScriptSourceArchive(root.Path, folder);
		const int length = 8 * 1024 * 1024;
		using (var file = File.Create(root.Combine("tool"))) {
			file.Write([0x7f, (byte)'E', (byte)'L', (byte)'F', 0]);
			file.SetLength(length);
		}
		long before = GC.GetAllocatedBytesForCurrentThread();
		var capture = archive.Capture("tool");
		long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

		Assert.Null(capture.Version);
		Assert.Contains("text file", capture.Error, StringComparison.Ordinal);
		Assert.False(Directory.Exists(folder));
		Assert.True(allocated < length / 4, $"Rejecting a binary header allocated {allocated:N0} bytes.");
	}

	[Fact]
	public async Task APipeWithoutAWriterIsUnavailableForCapture() {
		if (OperatingSystem.IsWindows()) return;
		using var root = new TempDirectory("weavie-script-fifo");
		using var mkfifo = Process.Start(new ProcessStartInfo("mkfifo") { ArgumentList = { root.Combine("entry") } })!;
		await mkfifo.WaitForExitAsync();
		Assert.Equal(0, mkfifo.ExitCode);
		var archive = new ScriptSourceArchive(root.Path, root.Combine("script-sources"));
		var capture = await Task.Run(() => archive.Capture("entry")).WaitAsync(TimeSpan.FromSeconds(5));
		Assert.Null(capture.Version);
		Assert.Contains("regular file", capture.Error, StringComparison.Ordinal);
	}

	[Fact]
	public async Task RestoreTrimsStoppedRunsAndPrunesOnlyUnreferencedBytes() {
		await using var fixture = new ScriptFixture();
		var scripts = await fixture.OpenAsync();
		string entry = Path.Combine(Path.GetDirectoryName(fixture.StorePath)!, "watch.py");
		File.WriteAllText(entry, "armed");
		var script = await scripts.ArmAsync(new("watch", "Watch", "python watch.py", 60, 30), CancellationToken.None);
		foreach (string next in new[] { "middle", "last" }) {
			(await fixture.Process.NextAsync()).End(0);
			await Wait.UntilAsync(() => fixture.Script("watch").State == ScriptState.Armed);
			File.WriteAllText(entry, next);
			fixture.Time.Advance(TimeSpan.FromMinutes(1));
		}
		(await fixture.Process.NextAsync()).End(0);
		await Wait.UntilAsync(() => fixture.Script("watch").State == ScriptState.Armed);
		await scripts.StopAsync(script.Id, CancellationToken.None);
		Assert.Equal(3, fixture.Script("watch").Runs.Count);
		await scripts.DisposeAsync();
		fixture.Settings.Set(ScriptSettings.KeptRuns, JsonSerializer.SerializeToElement(1));
		scripts = await fixture.OpenAsync();
		var run = Assert.Single(fixture.Script("watch").Runs);
		Assert.Equal("last", scripts.ReadSource(script.Id, run.Source!.Version!));
		Assert.Equal("armed", scripts.ReadSource(script.Id, script.Source!.Armed.Version!));
		Assert.Equal(2, Directory.GetFiles(Path.Combine(fixture.WorkspaceDirectory, "script-sources")).Length);
		Assert.Single(ArmedScriptsDocument.Read(File.ReadAllText(fixture.StorePath)).Scripts.Single().Runs);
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
