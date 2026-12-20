using Weavie.Hosting.Desktop;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed partial class DesktopReplacementTests {
	[Theory]
	[InlineData(false, null)]
	[InlineData(true, null)]
	[InlineData(false, "Weavie could not reopen automatically.")]
	public async Task UsableStartupReportsOnceAndRemovesOnlyItsOwnBackup(bool twoMoves, string? relaunchFailure) {
		using var fixture = new InstallFixture(zip: OperatingSystem.IsWindows());
		using var install = await AuthorizeAsync(fixture);
		var prepared = install.Prepared;
		var receipts = new DesktopInstallReceipts(fixture.Root + " receipts");
		await prepared.StageHelperAsync(CancellationToken.None);
		receipts.Record(prepared);
		var installer = twoMoves ? new DesktopReplacementInstaller(new TwoMoveChanges((_, _, _) => { })) : new DesktopReplacementInstaller();
		var outcome = installer.Apply(install);
		install.Dispose();
		if (relaunchFailure is not null) {
			new DesktopInstallJournal(prepared).Record(outcome.State, outcome.Backup, relaunchFailure, first: false);
		}
		string backup = new DesktopInstallJournal(prepared).BackupPath(outcome.Backup);
		string unrelated = Path.Combine(Path.GetDirectoryName(fixture.Root)!, $".weavie-backup-{Guid.NewGuid():N}");
		Directory.CreateDirectory(unrelated);
		var startup = new DesktopInstallStartup(receipts);
		var notices = new List<DesktopInstallNotice>();
		Task<bool> Show(DesktopInstallNotice notice, CancellationToken _) {
			notices.Add(notice);
			return Task.FromResult(true);
		}

		// Merely opening the new executable gives no acknowledgement. A window that disappears cannot give one either.
		Assert.True(Directory.Exists(backup));
		await startup.AcknowledgeAsync(fixture.Executable, prepared.Plan.Target, (_, _) => Task.FromResult(false), CancellationToken.None);
		Assert.True(Directory.Exists(backup));
		await startup.AcknowledgeAsync(fixture.Executable, prepared.Plan.Target, Show, CancellationToken.None);
		await new DesktopInstallStartup(receipts).AcknowledgeAsync(fixture.Executable, prepared.Plan.Target, Show, CancellationToken.None);

		var notice = Assert.Single(notices);
		Assert.Equal(106, notice.InstalledBuild);
		Assert.Equal(relaunchFailure, notice.Error);
		Assert.False(Directory.Exists(backup));
		Assert.False(Directory.Exists(prepared.StagingRoot));
		Assert.True(Directory.Exists(unrelated));
		Assert.Equal("keep", File.ReadAllText(fixture.Neighbor));
		Assert.Equal("build 106", File.ReadAllText(fixture.Executable));
	}

	[Fact]
	public async Task ConcurrentUsableWindowsShareOneDurableClaim() {
		using var fixture = new InstallFixture(zip: OperatingSystem.IsWindows());
		using var install = await AuthorizeAsync(fixture);
		var prepared = install.Prepared;
		var receipts = new DesktopInstallReceipts(fixture.Root + " receipts");
		receipts.Record(prepared);
		new DesktopReplacementInstaller().Apply(install);
		install.Dispose();
		var showing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var displayed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
		var first = new DesktopInstallStartup(receipts).AcknowledgeAsync(fixture.Executable, prepared.Plan.Target, (_, _) => {
			showing.SetResult();
			return displayed.Task;
		}, CancellationToken.None);
		await showing.Task;
		try {
			await new DesktopInstallStartup(receipts).AcknowledgeAsync(fixture.Executable, prepared.Plan.Target,
				(_, _) => throw new InvalidOperationException("The first window owns the notice."), CancellationToken.None);
		} finally {
			displayed.SetResult(true);
			await first;
		}
		Assert.Empty(receipts.ForInstallation(prepared.InstalledRoot));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task StartupPreservesUnrecognizedStagingAndChangedBackup(bool extraInStaging) {
		using var fixture = new InstallFixture(zip: OperatingSystem.IsWindows());
		using var install = await AuthorizeAsync(fixture);
		var prepared = install.Prepared;
		var receipts = new DesktopInstallReceipts(fixture.Root + " receipts");
		receipts.Record(prepared);
		var outcome = new DesktopReplacementInstaller().Apply(install);
		install.Dispose();
		string backup = new DesktopInstallJournal(prepared).BackupPath(outcome.Backup);
		string directory = extraInStaging ? prepared.StagingRoot : backup;
		string added = Path.Combine(directory, "unrelated.txt");
		var originalTime = Directory.GetLastWriteTimeUtc(directory);
		File.WriteAllText(added, "keep");
		var startup = new DesktopInstallStartup(receipts);
		int notices = 0;
		Task<bool> Show(DesktopInstallNotice _, CancellationToken __) {
			notices++;
			return Task.FromResult(true);
		}
		await Assert.ThrowsAsync<InvalidDataException>(() =>
			startup.AcknowledgeAsync(fixture.Executable, prepared.Plan.Target, Show, CancellationToken.None));
		Assert.Equal("keep", File.ReadAllText(added));
		Assert.Equal("build 104", File.ReadAllText(Path.Combine(backup, fixture.Entry)));
		Assert.Equal(1, notices);

		File.Delete(added);
		Directory.SetLastWriteTimeUtc(directory, originalTime);
		await startup.AcknowledgeAsync(fixture.Executable, prepared.Plan.Target, Show, CancellationToken.None);
		Assert.False(Directory.Exists(backup));
		Assert.Equal(1, notices);
	}

	[Fact]
	public async Task AFailedSwapReportsTheRestorationOnceAndRetiresTheUnusedTree() {
		using var fixture = new InstallFixture(zip: OperatingSystem.IsWindows());
		using var install = await AuthorizeAsync(fixture);
		var prepared = install.Prepared;
		var receipts = new DesktopInstallReceipts(fixture.Root + " receipts");
		receipts.Record(prepared);
		var changes = new TwoMoveChanges((attempt, _, _) => {
			if (attempt == 2) throw new IOException("Injected failure.");
		});
		var outcome = new DesktopReplacementInstaller(changes).Apply(install);
		install.Dispose();
		var startup = new DesktopInstallStartup(receipts);
		var notices = new List<DesktopInstallNotice>();
		Task<bool> Show(DesktopInstallNotice notice, CancellationToken _) {
			notices.Add(notice);
			return Task.FromResult(true);
		}
		await startup.AcknowledgeAsync(fixture.Executable, prepared.Plan.Running, Show, CancellationToken.None);
		await startup.AcknowledgeAsync(fixture.Executable, prepared.Plan.Running, Show, CancellationToken.None);
		var notice = Assert.Single(notices);
		Assert.Null(notice.InstalledBuild);
		Assert.Contains("restored the previous build", notice.Error, StringComparison.Ordinal);
		Assert.Equal(DesktopInstallState.Restored, outcome.State);
		Assert.False(Directory.Exists(prepared.StagingRoot));
		Assert.Equal("build 104", File.ReadAllText(fixture.Executable));
		Assert.Equal("keep", File.ReadAllText(fixture.Neighbor));
	}

	[Fact]
	public async Task ATruncatedReceiptDoesNotBlockRecoveryOfAnotherInstallAttempt() {
		using var fixture = new InstallFixture(zip: OperatingSystem.IsWindows());
		using var install = await AuthorizeAsync(fixture);
		var prepared = install.Prepared;
		var receipts = new DesktopInstallReceipts(fixture.Root + " receipts");
		receipts.Record(prepared);
		string valid = Assert.Single(receipts.ForInstallation(prepared.InstalledRoot));
		string broken = Path.Combine(Path.GetDirectoryName(valid)!, $"{Guid.NewGuid():N}.json");
		File.WriteAllText(broken, "{");
		new DesktopReplacementInstaller().Apply(install);
		install.Dispose();

		var notices = new List<DesktopInstallNotice>();
		await new DesktopInstallStartup(receipts).AcknowledgeAsync(fixture.Executable, prepared.Plan.Target, (notice, _) => {
			notices.Add(notice);
			return Task.FromResult(true);
		}, CancellationToken.None);
		Assert.Contains(notices, notice => notice.InstalledBuild == 106);
		Assert.Contains(notices, notice => notice.Error?.Contains("receipt could not be read", StringComparison.Ordinal) == true);
		Assert.Empty(receipts.ForInstallation(prepared.InstalledRoot));
		Assert.False(Directory.Exists(prepared.StagingRoot));
	}

	[Fact]
	public async Task ADeferredUpdateRetiresOnlyItsVerifiedStagingAndKeepsTheInstalledBuild() {
		using var fixture = new InstallFixture(zip: OperatingSystem.IsWindows());
		using var prepared = await fixture.PrepareAsync(fixture.Archive());
		await prepared.StageHelperAsync(CancellationToken.None);
		var journal = new DesktopInstallJournal(prepared);
		journal.Record(DesktopInstallState.Deferred, DesktopBackupLocation.None, "Another instance is open.", first: true);
		prepared.RelinquishStaging();
		var receipts = new DesktopInstallReceipts(fixture.Root + " receipts");
		receipts.Record(prepared);
		var notices = new List<DesktopInstallNotice>();
		await new DesktopInstallStartup(receipts).AcknowledgeAsync(fixture.Executable, fixture.Installed, (notice, _) => {
			notices.Add(notice);
			return Task.FromResult(true);
		}, CancellationToken.None);
		Assert.Contains("Another instance is open", Assert.Single(notices).Error, StringComparison.Ordinal);
		Assert.Empty(receipts.ForInstallation(prepared.InstalledRoot));
		fixture.AssertIntact();
	}

	[Fact]
	public async Task InterruptedSwapRetainsItsBackupEvenWhenTheReplacementOpens() {
		using var fixture = new InstallFixture(zip: OperatingSystem.IsWindows());
		using var install = await AuthorizeAsync(fixture);
		var prepared = install.Prepared;
		var receipts = new DesktopInstallReceipts(fixture.Root + " receipts");
		receipts.Record(prepared);
		var journal = new DesktopInstallJournal(prepared);
		journal.Record(DesktopInstallState.Installing, DesktopBackupLocation.Sibling, detail: null, first: true);
		prepared.RelinquishStaging();
		string backup = journal.BackupPath(DesktopBackupLocation.Sibling);
		Directory.Move(prepared.InstalledRoot, backup);
		Directory.Move(prepared.ReplacementRoot, prepared.InstalledRoot);
		install.Dispose();

		var notices = new List<DesktopInstallNotice>();
		await new DesktopInstallStartup(receipts).AcknowledgeAsync(fixture.Executable, prepared.Plan.Target, (notice, _) => {
			notices.Add(notice);
			return Task.FromResult(true);
		}, CancellationToken.None);

		var warning = Assert.Single(notices);
		Assert.Null(warning.InstalledBuild);
		Assert.Contains(backup, warning.Error, StringComparison.Ordinal);
		Assert.Equal("build 104", File.ReadAllText(Path.Combine(backup, fixture.Entry)));
		Assert.Equal(DesktopInstallState.Installing, DesktopInstallJournal.Read(prepared.StagingRoot).State);
	}
}
