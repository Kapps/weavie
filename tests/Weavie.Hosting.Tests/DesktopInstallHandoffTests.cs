using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using Weavie.Hosting.Desktop;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class DesktopInstallHandoffTests {
	[Fact]
	public async Task ExitingBeforeConsentRefusesTheHandoff() {
		if (!IsPortablePlatform) return;
		using var install = new InstallFixture();
		using var parent = install.Start();
		Assert.Equal("ready", await parent.ReadAsync());
		parent.Process.Kill();
		Assert.Contains("pipe closed before the handoff", await parent.ReadAsync(), StringComparison.Ordinal);
		Assert.False(File.Exists(Path.Combine(install.Staging, DesktopInstallJournal.FileName)));
		install.AssertUntouched();
	}

	[Theory]
	[InlineData("quit", "authorized False")]
	[InlineData("restart", "authorized True")]
	public async Task AuthorizationWaitsForParentExitAndCarriesOnlyTheDecidedRelaunch(string action, string expected) {
		if (!IsPortablePlatform) return;
		using var install = new InstallFixture();
		using var parent = install.Start(action);
		Assert.Equal("ready", await parent.ReadAsync());
		await parent.SendAsync();
		Assert.Equal("committed", await parent.ReadAsync());
		using (DesktopInstallLock.EnterApplication(install.Executable, install.Layout)) {
			Assert.False(parent.Process.HasExited);
		}
		await parent.SendAsync();
		Assert.Equal(expected, await parent.ReadAsync());
		install.AssertUntouched();
	}

	[Fact]
	public async Task AnotherProcessDefersTheInstallWhileAnIndependentRootDoesNot() {
		if (!IsPortablePlatform) return;
		using var install = new InstallFixture();
		using var other = new InstallFixture();
		using var running = install.Hold();
		Assert.Equal("holding", await running.ReadAsync());

		using (var parent = install.Start()) {
			Assert.Equal("ready", await parent.ReadAsync());
			await parent.SendAsync();
			Assert.Equal("committed", await parent.ReadAsync());
			await parent.SendAsync();
			Assert.Contains("Another Weavie process still owns", await parent.ReadAsync(), StringComparison.Ordinal);
			var outcome = DesktopInstallJournal.Read(install.Staging);
			Assert.Equal(DesktopInstallState.Deferred, outcome.State);
			Assert.Equal(DesktopBackupLocation.None, outcome.Backup);
		}
		using (var independent = other.Start()) {
			Assert.Equal("ready", await independent.ReadAsync());
			await independent.SendAsync();
			Assert.Equal("committed", await independent.ReadAsync());
			await independent.SendAsync();
			Assert.Equal("authorized False", await independent.ReadAsync());
		}
		Assert.False(running.Process.HasExited);
		await running.SendAsync();
		install.AssertUntouched();
		other.AssertUntouched();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RejectsEitherTreeChangingAfterConsent(bool replacement) {
		if (!IsPortablePlatform) return;
		using var install = new InstallFixture();
		using var parent = install.Start();
		Assert.Equal("ready", await parent.ReadAsync());
		await parent.SendAsync();
		Assert.Equal("committed", await parent.ReadAsync());
		string root = replacement ? Path.Combine(install.Staging, install.Layout.ArchiveRoot) : install.Root;
		string asset = Path.Combine(root, "wwwroot", "index.html");
		var stamp = File.GetLastWriteTimeUtc(asset);
		File.WriteAllText(asset, "other");
		File.SetLastWriteTimeUtc(asset, stamp);
		await parent.SendAsync();
		Assert.Contains("desktop tree changed", await parent.ReadAsync(), StringComparison.Ordinal);
		var outcome = DesktopInstallJournal.Read(install.Staging);
		Assert.Equal(DesktopInstallState.Failed, outcome.State);
		Assert.Equal(DesktopBackupLocation.None, outcome.Backup);
		Assert.Equal("other", File.ReadAllText(asset));
		install.AssertUntouched();
	}

	[Fact]
	public async Task ConsentForAnotherArchiveCannotAuthorizeInstallation() {
		if (!IsPortablePlatform) return;
		using var install = new InstallFixture();
		using var parent = install.Start("wrong-archive");
		Assert.Equal("ready", await parent.ReadAsync());
		await parent.SendAsync();
		string[] results = [await parent.ReadAsync(), await parent.ReadAsync()];
		Assert.Contains(results, line => line.Contains("did not approve the archive", StringComparison.Ordinal));
		Assert.Contains(results, line => line.Contains("pipe closed before the handoff", StringComparison.Ordinal));
		install.AssertUntouched();
	}

	[Fact]
	public void BindingRejectsAHelperFromAnotherInstallationOrAnUnrelatedExecutable() {
		if (!IsPortablePlatform) return;
		using var install = new InstallFixture();
		using var other = new InstallFixture();
		var plan = new DesktopReplacementPlan(Guid.NewGuid(), install.Running, install.Target, new string('a', 64), new string('b', 64), null) {
			UpdaterComponents = new(new string('c', 64), null),
		};
		string staging = DesktopReplacementPlan.StagingPath(install.Root, plan.StagingId);
		Directory.CreateDirectory(staging);
		string expectedHelper = Path.Combine(staging, install.Layout.HelperPath);
		using var prepared = plan.Bind(install.Executable, expectedHelper, install.Layout);
		Assert.Equal(install.Root, prepared.InstalledRoot);
		Assert.Throws<InvalidDataException>(() => plan.Bind(other.Executable, expectedHelper, install.Layout));
		Assert.Throws<InvalidDataException>(() => plan.Bind(install.Neighbor, expectedHelper, install.Layout));
		Assert.Throws<InvalidDataException>(() => plan.Bind(install.Executable, other.Executable, install.Layout));
		install.AssertUntouched();
		other.AssertUntouched();
	}

	private static bool IsPortablePlatform => RuntimeInformation.RuntimeIdentifier is "linux-x64" or "win-x64";

	private sealed class InstallFixture : IDisposable {
		private readonly TempDirectory _temp = new("desktop-handoff");
		private readonly string _archive;
		private readonly string _entry = OperatingSystem.IsWindows() ? "Weavie.exe" : "Weavie";
		private readonly long _executableLength;

		internal InstallFixture() {
			Root = _temp.CreateDirectory("renamed installed app");
			string probe = Path.Combine(AppContext.BaseDirectory, "DesktopHandoffProbe");
			foreach (string source in Directory.EnumerateFiles(probe)) {
				string name = Path.GetFileName(source);
				if (name is "Weavie.DesktopHandoffProbe" or "Weavie.DesktopHandoffProbe.exe") {
					File.Copy(source, Executable);
					File.Copy(source, Path.Combine(Root, Layout.HelperPath));
				} else {
					File.Copy(source, Path.Combine(Root, name));
				}
			}
			_executableLength = new FileInfo(Executable).Length;
			WriteContents(Root, Running);
			Neighbor = _temp.Combine("unrelated");
			File.WriteAllText(Neighbor, "keep");

			string archiveRoot = _temp.CreateDirectory("archive contents");
			string next = Directory.CreateDirectory(Path.Combine(archiveRoot, Layout.ArchiveRoot)).FullName;
			WriteExecutable(Path.Combine(next, _entry));
			WriteExecutable(Path.Combine(next, Layout.HelperPath));
			WriteContents(next, Target);
			_archive = _temp.Combine(OperatingSystem.IsWindows() ? "update.zip" : "update.tar.gz");
			if (OperatingSystem.IsWindows()) {
				ZipFile.CreateFromDirectory(archiveRoot, _archive);
			} else {
				using var output = File.Create(_archive);
				using var gzip = new GZipStream(output, CompressionLevel.Fastest);
				TarFile.CreateFromDirectory(archiveRoot, gzip, includeBaseDirectory: false);
			}
		}

		internal DesktopInstallLayout Layout { get; } = new(RuntimeInformation.RuntimeIdentifier);
		internal DesktopPackageIdentity Running => new("stable", "1.2.3", 104, Layout.Platform, new string('a', 40));
		internal DesktopPackageIdentity Target => Running with { Build = 106, Commit = new string('b', 40) };
		internal string Root { get; }
		internal string Neighbor { get; }
		internal string Executable => Path.Combine(Root, _entry);
		internal string Staging => Directory.GetDirectories(Path.GetDirectoryName(Root)!, ".weavie-update-*").Single();

		internal Probe Start() => Start("quit");
		internal Probe Start(string action) => new(Executable, [_archive, action]);
		internal Probe Hold() => new(Executable, ["hold"]);

		internal void AssertUntouched() {
			Assert.Equal(_executableLength, new FileInfo(Executable).Length);
			Assert.Equal(Running, DesktopPackageIdentity.Load(Root, "1.2.3.104", Layout.Platform));
			Assert.Equal("keep", File.ReadAllText(Neighbor));
		}

		public void Dispose() => _temp.Dispose();

		private static void WriteContents(string root, DesktopPackageIdentity identity) {
			Directory.CreateDirectory(Path.Combine(root, "wwwroot"));
			File.WriteAllText(Path.Combine(root, "wwwroot", "index.html"), "index");
			File.WriteAllText(Path.Combine(root, DesktopPackageIdentity.FileName),
				$$"""{"channel":"{{identity.Channel}}","version":"{{identity.Version}}","build":{{identity.Build}},"platform":"{{identity.Platform}}","commit":"{{identity.Commit}}"}""");
			string[] files = [.. Directory.EnumerateFiles(root).Select(path => Path.GetFileName(path)), "wwwroot/index.html", DesktopInstallInventory.FileName];
			string inventory = JsonSerializer.Serialize(new DesktopInstallInventory(files, ["wwwroot"]),
				DesktopInstallInventoryJson.Default.DesktopInstallInventory);
			File.WriteAllText(Path.Combine(root, DesktopInstallInventory.FileName), inventory);
		}

		private static void WriteExecutable(string path) {
			File.WriteAllText(path, "new executable");
			if (!OperatingSystem.IsWindows()) {
				File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			}
		}
	}

	private sealed class Probe : IDisposable {
		private readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(30));

		internal Probe(string executable, string[] args) {
			var start = new ProcessStartInfo(executable) {
				WorkingDirectory = Path.GetDirectoryName(executable)!,
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				UseShellExecute = false,
			};
			foreach (string argument in args) start.ArgumentList.Add(argument);
			Process = Process.Start(start)!;
		}

		internal Process Process { get; }

		internal async Task<string> ReadAsync() => await Process.StandardOutput.ReadLineAsync(_timeout.Token)
			?? throw new EndOfStreamException("The handoff probe closed stdout.");

		internal Task SendAsync() => Process.StandardInput.WriteLineAsync();

		public void Dispose() {
			if (!Process.HasExited) {
				Process.Kill(entireProcessTree: true);
			}
			Process.WaitForExit();
			Process.Dispose();
			_timeout.Dispose();
		}
	}
}
