using Weavie.Hosting.Desktop;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed partial class DesktopReplacementTests {
	[Fact]
	public async Task NativeReplacementKeepsACompletePreviousBuildUntilStartup() {
		using var fixture = new InstallFixture(zip: OperatingSystem.IsWindows());
		using var install = await AuthorizeAsync(fixture);
		var prepared = install.Prepared;
		var installer = new DesktopReplacementInstaller();

		var outcome = installer.Apply(install);

		Assert.Equal(DesktopInstallState.AwaitingStartup, outcome.State);
		Assert.Equal(Path.GetFileName(fixture.Root), outcome.InstallName);
		AssertRecorded(prepared, outcome);
		string backup = new DesktopInstallJournal(prepared).BackupPath(outcome.Backup);
		await AssertTreeAsync(prepared, backup, prepared.Plan.Running, prepared.Plan.InstalledFingerprint);
		await AssertTreeAsync(prepared, prepared.InstalledRoot, prepared.Plan.Target, prepared.Plan.ReplacementFingerprint);
		Assert.Throws<IOException>(() => installer.Apply(install));
		install.Dispose();
		AssertRecorded(prepared, outcome);
		Assert.Equal("build 104", File.ReadAllText(Path.Combine(backup, fixture.Entry)));
		Assert.Equal("keep", File.ReadAllText(fixture.Neighbor));
	}

	[Theory]
	[InlineData(0, false, "AwaitingStartup", 2)]
	[InlineData(1, false, "Failed", 1)]
	[InlineData(2, false, "Restored", 3)]
	[InlineData(2, true, "RecoveryRequired", 3)]
	public async Task TwoMovesRetainOrRestoreThePreviousTree(int failAt, bool failRecovery, string expected, int moveCount) {
		using var fixture = new InstallFixture(zip: OperatingSystem.IsWindows());
		using var install = await AuthorizeAsync(fixture);
		var prepared = install.Prepared;
		var changes = new TwoMoveChanges((attempt, _, _) => {
			var intent = DesktopInstallJournal.Read(prepared.StagingRoot);
			Assert.Equal(DesktopInstallState.Installing, intent.State);
			Assert.Equal(DesktopBackupLocation.Sibling, intent.Backup);
			if (attempt == failAt || (attempt == 3 && failRecovery)) {
				throw new IOException($"Injected failure at move {attempt}.");
			}
		});

		var outcome = new DesktopReplacementInstaller(changes).Apply(install);

		Assert.Equal(expected, outcome.State.ToString());
		Assert.Equal(moveCount, changes.Calls);
		AssertRecorded(prepared, outcome);
		string backup = new DesktopInstallJournal(prepared).BackupPath(outcome.Backup);
		if (failAt == 0) {
			await AssertTreeAsync(prepared, backup, prepared.Plan.Running, prepared.Plan.InstalledFingerprint);
			await AssertTreeAsync(prepared, prepared.InstalledRoot, prepared.Plan.Target, prepared.Plan.ReplacementFingerprint);
			Assert.False(Directory.Exists(prepared.ReplacementRoot));
		} else {
			Assert.Contains($"Injected failure at move {failAt}.", outcome.Detail, StringComparison.Ordinal);
			await AssertTreeAsync(prepared, prepared.ReplacementRoot, prepared.Plan.Target, prepared.Plan.ReplacementFingerprint);
			if (failRecovery) {
				Assert.Contains("Injected failure at move 3.", outcome.Detail, StringComparison.Ordinal);
				Assert.Contains(backup, outcome.Detail, StringComparison.Ordinal);
				Assert.Contains(prepared.InstalledRoot, outcome.Detail, StringComparison.Ordinal);
				Assert.Contains(DesktopUpdateStatus.ReleasePage, outcome.Detail, StringComparison.Ordinal);
				Assert.False(Directory.Exists(prepared.InstalledRoot));
				await AssertTreeAsync(prepared, backup, prepared.Plan.Running, prepared.Plan.InstalledFingerprint);
			} else {
				Assert.False(Directory.Exists(backup));
				await AssertTreeAsync(prepared, prepared.InstalledRoot, prepared.Plan.Running, prepared.Plan.InstalledFingerprint);
			}
		}
		Assert.Equal("keep", File.ReadAllText(fixture.Neighbor));
	}

	[Fact]
	public async Task RealExchangeFailureDoesNotStartTheTwoMovePath() {
		using var fixture = new InstallFixture(zip: OperatingSystem.IsWindows());
		using var install = await AuthorizeAsync(fixture);
		var prepared = install.Prepared;
		var changes = new TwoMoveChanges((_, _, _) => Assert.Fail("A failed exchange must stop the install.")) {
			Exchange = (_, _) => {
				var intent = DesktopInstallJournal.Read(prepared.StagingRoot);
				Assert.Equal(DesktopInstallState.Installing, intent.State);
				Assert.Equal(DesktopBackupLocation.StagedTree, intent.Backup);
				throw new IOException("Injected exchange failure.");
			},
		};

		var outcome = new DesktopReplacementInstaller(changes).Apply(install);

		Assert.Equal(DesktopInstallState.Failed, outcome.State);
		Assert.Contains("Injected exchange failure.", outcome.Detail, StringComparison.Ordinal);
		AssertRecorded(prepared, outcome);
		await AssertTreeAsync(prepared, prepared.InstalledRoot, prepared.Plan.Running, prepared.Plan.InstalledFingerprint);
		await AssertTreeAsync(prepared, prepared.ReplacementRoot, prepared.Plan.Target, prepared.Plan.ReplacementFingerprint);
	}

	[Fact]
	public async Task AnOccupiedBackupPathIsPreserved() {
		using var fixture = new InstallFixture(zip: OperatingSystem.IsWindows());
		using var install = await AuthorizeAsync(fixture);
		var prepared = install.Prepared;
		string backup = new DesktopInstallJournal(prepared).BackupPath(DesktopBackupLocation.Sibling);
		Directory.CreateDirectory(backup);
		File.WriteAllText(Path.Combine(backup, "unrelated.txt"), "keep");

		var outcome = new DesktopReplacementInstaller(new TwoMoveChanges((_, _, _) => { })).Apply(install);

		Assert.Equal(DesktopInstallState.Failed, outcome.State);
		Assert.Equal("keep", File.ReadAllText(Path.Combine(backup, "unrelated.txt")));
		await AssertTreeAsync(prepared, prepared.InstalledRoot, prepared.Plan.Running, prepared.Plan.InstalledFingerprint);
		await AssertTreeAsync(prepared, prepared.ReplacementRoot, prepared.Plan.Target, prepared.Plan.ReplacementFingerprint);
	}

	[Fact]
	public async Task RecoveryDoesNotReplaceAnUnexpectedDirectoryAtTheOriginalPath() {
		using var fixture = new InstallFixture(zip: OperatingSystem.IsWindows());
		using var install = await AuthorizeAsync(fixture);
		var prepared = install.Prepared;
		var changes = new TwoMoveChanges((attempt, _, destination) => {
			if (attempt == 2) {
				Directory.CreateDirectory(destination);
			}
		});

		var outcome = new DesktopReplacementInstaller(changes).Apply(install);

		Assert.Equal(DesktopInstallState.RecoveryRequired, outcome.State);
		AssertRecorded(prepared, outcome);
		Assert.Empty(Directory.EnumerateFileSystemEntries(prepared.InstalledRoot));
		string backup = new DesktopInstallJournal(prepared).BackupPath(outcome.Backup);
		await AssertTreeAsync(prepared, backup, prepared.Plan.Running, prepared.Plan.InstalledFingerprint);
		await AssertTreeAsync(prepared, prepared.ReplacementRoot, prepared.Plan.Target, prepared.Plan.ReplacementFingerprint);
	}

	[Fact]
	public async Task InterruptionAfterMovingTheOriginalLeavesAnIdentifiableBackup() {
		using var fixture = new InstallFixture(zip: OperatingSystem.IsWindows());
		using var install = await AuthorizeAsync(fixture);
		var prepared = install.Prepared;
		var changes = new TwoMoveChanges((attempt, _, _) => {
			if (attempt == 2) {
				throw new OperationCanceledException("The helper stopped before moving the replacement.");
			}
		});

		Assert.Throws<OperationCanceledException>(() => new DesktopReplacementInstaller(changes).Apply(install));

		var intent = DesktopInstallJournal.Read(prepared.StagingRoot);
		Assert.Equal(DesktopInstallState.Installing, intent.State);
		Assert.Equal(DesktopBackupLocation.Sibling, intent.Backup);
		install.Dispose();
		Assert.False(Directory.Exists(prepared.InstalledRoot));
		await AssertTreeAsync(prepared, new DesktopInstallJournal(prepared).BackupPath(intent.Backup),
			prepared.Plan.Running, prepared.Plan.InstalledFingerprint);
		await AssertTreeAsync(prepared, prepared.ReplacementRoot, prepared.Plan.Target, prepared.Plan.ReplacementFingerprint);
	}

	private static async Task<DesktopAuthorizedInstall> AuthorizeAsync(InstallFixture fixture) {
		var prepared = await fixture.PrepareAsync(fixture.Archive());
		try {
			return new DesktopAuthorizedInstall(prepared, DesktopInstallLock.EnterReplacement(prepared), RelaunchDirectory: null);
		} catch {
			prepared.Dispose();
			throw;
		}
	}

	private static async Task AssertTreeAsync(DesktopPreparedReplacement prepared, string root, DesktopPackageIdentity identity, string fingerprint) {
		var snapshot = await prepared.Layout.InspectAsync(root, identity, CancellationToken.None);
		Assert.Equal(fingerprint, snapshot.Fingerprint());
	}

	private static void AssertRecorded(DesktopPreparedReplacement prepared, DesktopInstallOutcome outcome) {
		Assert.Equal(outcome, DesktopInstallJournal.Read(prepared.StagingRoot));
		Assert.Empty(Directory.EnumerateFiles(prepared.StagingRoot, ".outcome-*.tmp"));
	}

	private sealed class TwoMoveChanges(Action<int, string, string> beforeMove) : IDesktopDirectoryChanges {
		private readonly DesktopDirectoryChanges _native = new();
		internal Func<string, string, bool> Exchange { get; init; } = (_, _) => false;
		internal int Calls { get; private set; }

		public bool TryExchange(string first, string second) => Exchange(first, second);

		public void Move(string source, string destination) {
			beforeMove(++Calls, source, destination);
			_native.Move(source, destination);
		}
	}
}
