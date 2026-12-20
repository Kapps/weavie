using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Weavie.Core.FileSystem;
using Weavie.Hosting.Desktop;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed partial class DesktopReplacementTests {
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task PreparesRenamedInstallOnTheDestinationFilesystemWithoutTouchingItsNeighbors(bool zip) {
		using var fixture = new InstallFixture(zip);
		var verified = fixture.Archive();
		using (var prepared = await fixture.PrepareAsync(verified)) {
			Assert.Equal(PhysicalPath.Resolve(fixture.Root), prepared.InstalledRoot);
			string staging = Path.GetDirectoryName(prepared.ReplacementRoot)!;
			Assert.Equal(PhysicalPath.Resolve(Path.GetDirectoryName(fixture.Root)!), Path.GetDirectoryName(staging));
			Assert.Equal("Weavie", Path.GetFileName(prepared.ReplacementRoot));
			Assert.Equal("build 104", File.ReadAllText(fixture.Executable));
			string stagedEntry = Path.Combine(prepared.ReplacementRoot, fixture.Entry);
			Assert.Equal("build 106", File.ReadAllText(stagedEntry));
			Assert.Equal("asset", File.ReadAllText(Path.Combine(prepared.ReplacementRoot, "wwwroot", "assets", "app.css")));
			Assert.True(Directory.Exists(Path.Combine(prepared.ReplacementRoot, "empty")));
			if (!OperatingSystem.IsWindows()) {
				Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(staging));
				Assert.Equal(InstallFixture.ExecutableMode, File.GetUnixFileMode(stagedEntry));
				Assert.Equal(InstallFixture.ExecutableMode, File.GetUnixFileMode(Path.Combine(prepared.ReplacementRoot, fixture.Helper)));
			}
			await prepared.RevalidateAsync(CancellationToken.None);
		}
		fixture.AssertIntact();
	}

	[Theory]
	[InlineData(false, "Weavie/../../unrelated")]
	[InlineData(true, "Weavie/../../unrelated")]
	[InlineData(false, "/Weavie/file")]
	[InlineData(true, "/Weavie/file")]
	[InlineData(false, "Weavie/wwwroot\\index.html")]
	[InlineData(true, "Weavie/wwwroot/index.html:extra")]
	[InlineData(false, "Weavie/wwwroot/INDEX.html")]
	[InlineData(true, "Weavie/wwwroot/INDEX.html")]
	[InlineData(false, "Weavie/wwwroot")]
	[InlineData(true, "Weavie/wwwroot")]
	[InlineData(false, "Weavie/wwwroot/index.html")]
	[InlineData(true, "Weavie/wwwroot/index.html")]
	[InlineData(false, "Other/file")]
	[InlineData(true, "Weavie/AUX.txt")]
	[InlineData(true, "Weavie/wwwroot/index.html.")]
	public async Task RejectsUnsafeOrCollidingNames(bool zip, string name) {
		using var fixture = new InstallFixture(zip);
		await Assert.ThrowsAsync<InvalidDataException>(() => fixture.PrepareAsync(fixture.Archive(new() { ExtraName = name })));
		fixture.AssertIntact();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RejectsArchiveLinksAndNeverFollowsTheirTargets(bool zip) {
		using var fixture = new InstallFixture(zip);
		await Assert.ThrowsAsync<InvalidDataException>(() => fixture.PrepareAsync(fixture.Archive(new() { ExtraName = "Weavie/link", Link = true })));
		fixture.AssertIntact();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RejectsAnIncompleteTreeOrWrongStamp(bool zip) {
		using var fixture = new InstallFixture(zip);
		await Assert.ThrowsAsync<InvalidDataException>(() => fixture.PrepareAsync(fixture.Archive(new() { Omit = "wwwroot/assets/app.css" })));
		await Assert.ThrowsAsync<InvalidDataException>(() => fixture.PrepareAsync(fixture.Archive(new() { Omit = "empty" })));
		await Assert.ThrowsAsync<InvalidDataException>(() => fixture.PrepareAsync(fixture.Archive(new() { WrongStamp = true })));
		fixture.AssertIntact();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RejectsUnexpectedFilesAndDirectoriesInTheRunningInstallation(bool zip) {
		using var fixture = new InstallFixture(zip);
		var archive = fixture.Archive();
		string addition = Path.Combine(fixture.Root, "my-notes.txt");
		File.WriteAllText(addition, "my notes");
		await Assert.ThrowsAsync<InvalidDataException>(() => fixture.PrepareAsync(archive));
		Assert.Equal("my notes", File.ReadAllText(addition));
		File.Delete(addition);

		string folder = Path.Combine(fixture.Root, "my-folder");
		Directory.CreateDirectory(folder);
		await Assert.ThrowsAsync<InvalidDataException>(() => fixture.PrepareAsync(archive));
		Assert.True(Directory.Exists(folder));
		fixture.AssertIntact();
	}

	[Fact]
	public void DisposingUnixLeaseReleasesTheLockBeforeTheLastHandleReferenceCloses() {
		if (OperatingSystem.IsWindows()) return;
		using var fixture = new InstallFixture(zip: false);
		var layout = new DesktopInstallLayout(fixture.Installed.Platform);
		using var stamp = SecureFile.OpenRegularRead(fixture.Root, layout.StampPath);
		var handle = stamp.SafeFileHandle;
		bool held = false;
		try {
			using (DesktopInstallLock.EnterUnix(fixture.Root, stamp, exclusive: true)) {
				// Keep the open file description alive as a concurrent fork does until exec.
				handle.DangerousAddRef(ref held);
				Assert.Throws<DesktopInstallationBusyException>(() => DesktopInstallLock.EnterApplication(fixture.Executable, layout));
			}
			using var running = DesktopInstallLock.EnterApplication(fixture.Executable, layout);
		} finally {
			if (held) handle.DangerousRelease();
		}
	}

	[Fact]
	public async Task ExclusiveInstallLeaseCoversBothTreesAndStillAllowsReadingTheirStamps() {
		using var fixture = new InstallFixture(zip: OperatingSystem.IsWindows());
		using var prepared = await fixture.PrepareAsync(fixture.Archive());
		var layout = prepared.Layout;
		using (DesktopInstallLock.EnterReplacement(prepared)) {
			Assert.Throws<DesktopInstallationBusyException>(() => DesktopInstallLock.EnterReplacement(prepared));
			Assert.Throws<DesktopInstallationBusyException>(() => DesktopInstallLock.EnterApplication(fixture.Executable, layout));
			string nextEntry = Path.Combine(prepared.ReplacementRoot, fixture.Entry);
			Assert.Throws<DesktopInstallationBusyException>(() => DesktopInstallLock.EnterApplication(nextEntry, layout));
			await prepared.RevalidateAsync(CancellationToken.None);
		}
		using var running = DesktopInstallLock.EnterApplication(fixture.Executable, layout);
	}

	[Fact]
	public async Task LinuxReplacementRequiresItsExecutableUpdater() {
		if (OperatingSystem.IsWindows()) {
			return;
		}
		using var fixture = new InstallFixture(zip: false);
		var missing = await Assert.ThrowsAsync<InvalidDataException>(() => fixture.PrepareAsync(fixture.Archive(new() { Omit = fixture.Helper })));
		Assert.Contains(fixture.Helper, missing.Message, StringComparison.Ordinal);

		File.SetUnixFileMode(Path.Combine(fixture.Root, fixture.Helper), UnixFileMode.UserRead);
		var mode = await Assert.ThrowsAsync<InvalidDataException>(() => fixture.PrepareAsync(fixture.Archive()));
		Assert.Contains("executable bit", mode.Message, StringComparison.Ordinal);
		fixture.AssertIntact();
	}

	[Fact]
	public async Task ApplicationLeaseRejectsAChangedIdentityAndReleasesItsLock() {
		using var fixture = new InstallFixture(zip: OperatingSystem.IsWindows());
		string platform = fixture.Installed.Platform;
		Assert.Throws<InvalidDataException>(() => DesktopInstallLock.OpenApplication(fixture.Executable, new Version(1, 2, 3, 105), platform));
		using var prepared = await fixture.PrepareAsync(fixture.Archive());
		var (package, lease) = DesktopInstallLock.OpenApplication(fixture.Executable, new Version(1, 2, 3, 104), platform);
		using (lease) {
			Assert.Equal(fixture.Installed, package);
			Assert.Throws<DesktopInstallationBusyException>(() => DesktopInstallLock.EnterReplacement(prepared));
		}
		using var install = DesktopInstallLock.EnterReplacement(prepared);
	}

	[Fact]
	public async Task RejectsALinkInAnOwnedPosition() {
		if (OperatingSystem.IsWindows()) {
			return; // Developer mode or administrator access is required to create a Windows symlink.
		}
		using var fixture = new InstallFixture(zip: false);
		string asset = Path.Combine(fixture.Root, "wwwroot", "assets", "app.css");
		File.Delete(asset);
		File.CreateSymbolicLink(asset, Path.GetRelativePath(Path.GetDirectoryName(asset)!, fixture.Neighbor));
		await Assert.ThrowsAsync<InvalidDataException>(() => fixture.PrepareAsync(fixture.Archive()));
		Assert.NotNull(new FileInfo(asset).LinkTarget);
		fixture.AssertIntact();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task LowDiskSpaceAfterWritingBeginsCleansOnlyOwnedStaging(bool zip) {
		using var fixture = new InstallFixture(zip);
		int calls = 0;
		var preparer = new DesktopReplacementPreparer(_ => calls++ == 0 ? long.MaxValue : 0);
		var failure = await Assert.ThrowsAsync<IOException>(() => fixture.PrepareAsync(fixture.Archive(), preparer));
		Assert.Contains("free space", failure.Message, StringComparison.Ordinal);
		Assert.Equal(2, calls);
		fixture.AssertIntact();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task DetectsSameLengthChangesInEitherTreeBeforeUse(bool changeReplacement) {
		using var fixture = new InstallFixture(zip: false);
		using var prepared = await fixture.PrepareAsync(fixture.Archive());
		string root = changeReplacement ? prepared.ReplacementRoot : prepared.InstalledRoot;
		string asset = Path.Combine(root, "wwwroot", "assets", "app.css");
		var timestamp = File.GetLastWriteTimeUtc(asset);
		File.WriteAllText(asset, "other");
		File.SetLastWriteTimeUtc(asset, timestamp);
		await Assert.ThrowsAsync<InvalidDataException>(() => prepared.RevalidateAsync(CancellationToken.None));
		Assert.Equal("other", File.ReadAllText(asset));
		Assert.Equal("keep", File.ReadAllText(fixture.Neighbor));
	}

	[Fact]
	public async Task DetectsTheInstalledTreeChangingWhilePreparing() {
		using var fixture = new InstallFixture(zip: false);
		var preparer = new DesktopReplacementPreparer(_ => {
			File.WriteAllText(fixture.Executable, "changed");
			return long.MaxValue;
		});
		await Assert.ThrowsAsync<InvalidDataException>(() => fixture.PrepareAsync(fixture.Archive(), preparer));
		fixture.AssertIntact("changed");
	}

	[Fact]
	public async Task DetectsCachedArchiveChangesBeforeExtraction() {
		using var fixture = new InstallFixture(zip: true);
		var downloaded = fixture.Archive();
		byte[] bytes = File.ReadAllBytes(downloaded.Path);
		bytes[^1] ^= 1;
		File.WriteAllBytes(downloaded.Path, bytes);
		var failure = await Assert.ThrowsAsync<InvalidDataException>(() => fixture.PrepareAsync(downloaded));
		Assert.Contains("cached desktop archive changed", failure.Message, StringComparison.Ordinal);
		fixture.AssertIntact();
	}

	[Theory]
	[InlineData("missing-proof")]
	[InlineData("wrong-proof")]
	[InlineData("wrong-identity")]
	[InlineData("wrong-archive")]
	public async Task PreparationRequiresTheRetainedEvidenceForTheExactArchive(string failure) {
		using var fixture = new InstallFixture(zip: OperatingSystem.IsWindows());
		using var downloaded = fixture.Archive();
		var release = downloaded.Release;
		var evidence = release.Evidence;
		var unsafeRelease = failure switch {
			"missing-proof" => release with { Evidence = new(evidence.Manifest, ReadOnlyMemory<byte>.Empty, evidence.Verifier) },
			"wrong-proof" => release with { Evidence = new(evidence.Manifest, new byte[] { 1 }, evidence.Verifier) },
			"wrong-identity" => release with { Identity = release.Identity with { Build = 108 } },
			_ => release with { Archive = release.Archive with { Sha256 = new string('b', 64) } },
		};
		using var changed = new DesktopDownloadedArchive(unsafeRelease, downloaded.Path);
		await Assert.ThrowsAsync<InvalidDataException>(() => fixture.PrepareAsync(changed));
		fixture.AssertIntact();
	}

	internal sealed class ArchiveOptions {
		internal string? ExtraName { get; init; }
		internal bool Link { get; init; }
		internal string? Omit { get; init; }
		internal bool WrongStamp { get; init; }
		internal int TargetBuild { get; init; } = 106;
	}

	internal sealed class InstallFixture : IDisposable {
		private readonly TempDirectory _temp = new("desktop-replacement");
		private readonly DesktopPackageIdentity _release;
		private readonly bool _zip;

		internal const UnixFileMode ExecutableMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
			| UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
		private const UnixFileMode AssetMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
		private static readonly string[] Folders = ["wwwroot", "wwwroot/assets", "empty"];

		internal InstallFixture(bool zip) : this(zip, "latest") { }

		internal InstallFixture(bool zip, string channel) {
			_zip = zip;
			Entry = zip ? "Weavie.exe" : "Weavie";
			Installed = new DesktopPackageIdentity("stable", "1.2.3", 104, zip ? "win-x64" : "linux-x64", new string('a', 40));
			Helper = new DesktopInstallLayout(Installed.Platform).HelperPath;
			_release = Installed with { Channel = channel, Build = 106, Commit = new string('b', 40) };
			Root = _temp.CreateDirectory("Renamed install");
			foreach (string directory in Folders) {
				Directory.CreateDirectory(Path.Combine(Root, directory));
			}
			foreach (var (name, contents) in Files(Installed)) {
				File.WriteAllText(Path.Combine(Root, name), contents);
			}
			if (!OperatingSystem.IsWindows()) {
				File.SetUnixFileMode(Executable, ExecutableMode);
				File.SetUnixFileMode(Path.Combine(Root, Helper), ExecutableMode);
			}
			Neighbor = _temp.Combine("unrelated");
			File.WriteAllText(Neighbor, "keep");
			File.WriteAllText(Path.Combine(_temp.CreateDirectory("Weavie.backup"), "untouched"), "keep");
		}

		internal string Entry { get; }
		internal string Helper { get; }
		internal DesktopPackageIdentity Installed { get; }
		internal string Root { get; }
		internal string Neighbor { get; }
		internal string Executable => Path.Combine(Root, Entry);

		internal Task<DesktopPreparedReplacement> PrepareAsync(DesktopDownloadedArchive archive) => PrepareAsync(archive, new DesktopReplacementPreparer());

		internal Task<DesktopPreparedReplacement> PrepareAsync(DesktopDownloadedArchive archive, DesktopReplacementPreparer preparer) =>
			preparer.PrepareAsync(Executable, Installed, archive, CancellationToken.None);

		internal DesktopDownloadedArchive Archive() => Archive(new ArchiveOptions());

		internal DesktopDownloadedArchive Archive(ArchiveOptions options) {
			string path = _temp.Combine($"{Guid.NewGuid():N}.archive");
			var release = _release with { Build = options.TargetBuild };
			var files = Files(options.WrongStamp ? release with { Commit = new string('c', 40) } : release);
			var entries = Folders.Select(directory => (Name: directory + "/", Contents: (string?)null))
				.Concat(files.Select(file => (Name: file.Key, Contents: (string?)file.Value)))
				.Where(entry => entry.Name.TrimEnd('/') != options.Omit)
				.Select(entry => (Name: "Weavie/" + entry.Name, entry.Contents));
			using (var stream = File.Create(path)) {
				if (_zip) {
					using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
					foreach (var (name, contents) in entries) {
						WriteZip(zip, name, contents, link: false);
					}
					if (options.ExtraName is not null) {
						WriteZip(zip, options.ExtraName, "../../unrelated", options.Link);
					}
				} else {
					using var gzip = new GZipStream(stream, CompressionLevel.Fastest);
					using var tar = new TarWriter(gzip);
					foreach (var (name, contents) in entries) {
						WriteTar(tar, name, contents, link: false);
					}
					if (options.ExtraName is not null) {
						WriteTar(tar, options.ExtraName, "../../unrelated", options.Link);
					}
				}
			}
			byte[] bytes = File.ReadAllBytes(path);
			var archive = new DesktopReleaseArchive(10, _zip ? "weavie-win-x64.zip" : "weavie-linux-x64.tar.gz",
				bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)));
			var evidence = DesktopFixtureEvidence.Create(release, archive);
			return new DesktopDownloadedArchive(new DesktopReleaseCandidate(1, release, archive, evidence), path);
		}

		internal void AssertIntact() => AssertIntact("build 104");

		internal void AssertIntact(string expectedExecutable) {
			Assert.Equal(expectedExecutable, File.ReadAllText(Executable));
			Assert.Equal("keep", File.ReadAllText(Neighbor));
			Assert.Equal("keep", File.ReadAllText(_temp.Combine("Weavie.backup", "untouched")));
			Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(Root)!, ".weavie-update-*"));
		}

		public void Dispose() => _temp.Dispose();

		private Dictionary<string, string> Files(DesktopPackageIdentity identity) {
			Dictionary<string, string> files = new(StringComparer.Ordinal) {
				[Entry] = $"build {identity.Build}",
				[Helper] = $"updater {identity.Build}",
				["wwwroot/index.html"] = "index",
				["wwwroot/assets/app.css"] = "asset",
				[DesktopPackageIdentity.FileName] = $$"""{"channel":"{{identity.Channel}}","version":"{{identity.Version}}","build":{{identity.Build}},"platform":"{{identity.Platform}}","commit":"{{identity.Commit}}"}""",
			};
			var inventory = new DesktopInstallInventory([.. files.Keys, DesktopInstallInventory.FileName], Folders);
			files.Add(DesktopInstallInventory.FileName, JsonSerializer.Serialize(inventory, DesktopInstallInventoryJson.Default.DesktopInstallInventory));
			return files;
		}

		private void WriteZip(ZipArchive archive, string name, string? data, bool link) {
			var entry = archive.CreateEntry(name);
			int type = link ? 0xA000 : data is null ? 0x4000 : 0x8000;
			entry.ExternalAttributes = (type | (int)Mode(name, data)) << 16;
			if (data is not null) {
				using var stream = entry.Open();
				stream.Write(Encoding.UTF8.GetBytes(data));
			}
		}

		private void WriteTar(TarWriter archive, string name, string? data, bool link) {
			var entry = new PaxTarEntry(link ? TarEntryType.SymbolicLink : data is null ? TarEntryType.Directory : TarEntryType.RegularFile, name) {
				Mode = Mode(name, data),
			};
			using var stream = data is null ? null : new MemoryStream(Encoding.UTF8.GetBytes(data));
			if (link) {
				entry.LinkName = data!;
			} else if (stream is not null) {
				entry.DataStream = stream;
			}
			archive.WriteEntry(entry);
		}

		private UnixFileMode Mode(string name, string? data) =>
			data is null || name == "Weavie/" + Entry || name == "Weavie/" + Helper ? ExecutableMode : AssetMode;
	}
}
