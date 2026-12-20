using System.Text.Json;
using Weavie.Core.FileSystem;

namespace Weavie.Hosting.Desktop;

internal sealed record DesktopInstallNotice(Guid Id, int? InstalledBuild, string? Error);
internal sealed record DesktopInstallNoticeReceipt(bool Shown);

/// <summary>Reports outcomes to the first usable page and retires verified staging and backups.</summary>
internal sealed class DesktopInstallStartup(DesktopInstallReceipts receipts) {
	internal async Task AcknowledgeAsync(string executable, DesktopPackageIdentity running,
		Func<DesktopInstallNotice, CancellationToken, Task<bool>> show, CancellationToken ct) {
		var layout = new DesktopInstallLayout(running.Platform);
		string installed = layout.FindInstalledRoot(executable);
		var installation = new RunningInstallation(layout, installed, running);
		List<Exception> failures = [];
		foreach (string path in receipts.ForInstallation(installed)) {
			ct.ThrowIfCancellationRequested();
			try {
				if (!await AcknowledgeReceiptAsync(path, installation, show, ct).ConfigureAwait(false)) {
					break;
				}
			} catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException or JsonException) {
				failures.Add(new IOException($"Update attempt {Path.GetFileNameWithoutExtension(path)}. {failure.Message}", failure));
			}
		}
		ct.ThrowIfCancellationRequested();
		if (failures.Count > 0) {
			throw new InvalidDataException(string.Join("\n", failures.Select(failure => failure.Message)), new AggregateException(failures));
		}
	}

	private static async Task<bool> AcknowledgeReceiptAsync(string path, RunningInstallation installation,
		Func<DesktopInstallNotice, CancellationToken, Task<bool>> show, CancellationToken ct) {
		var (layout, installed, running) = installation;
		using var claim = TryClaim(path);
		if (claim is null) {
			return true;
		}
		string reported = Path.ChangeExtension(path, ".reported");
		var receiptId = Guid.ParseExact(Path.GetFileNameWithoutExtension(path), "N");
		if (ReadPlan(claim, receiptId) is not { } plan) {
			var warning = new DesktopInstallNotice(receiptId, null,
				"A desktop update receipt could not be read. Check the installation folder for a retained copy if you need to recover it.");
			if (await show(warning, ct).ConfigureAwait(false)) {
				RetireReceipt(claim, path, reported);
			}
			return true;
		}
		plan.Validate(layout);
		using var prepared = new DesktopPreparedReplacement(layout, installed, plan, source: null);
		if (!File.Exists(Path.Combine(prepared.StagingRoot, DesktopInstallJournal.FileName))) {
			if (File.Exists(reported) && !Directory.Exists(prepared.StagingRoot)) {
				RetireReceipt(claim, path, reported);
			}
			return true;
		}
		var outcome = DesktopInstallJournal.Read(prepared.StagingRoot);
		if (outcome.Plan != plan || !Path.GetFileName(installed).Equals(outcome.InstallName, PathIdentity.Comparison)) {
			return true;
		}
		bool unused = outcome.State is DesktopInstallState.Deferred or DesktopInstallState.Failed or DesktopInstallState.Restored;
		if (!unused && plan.Running != running && plan.Target != running) {
			return true;
		}
		bool succeeded = outcome.State == DesktopInstallState.AwaitingStartup && plan.Target == running;
		if (!File.Exists(reported)) {
			if (!unused || plan.Running == running) {
				var notice = new DesktopInstallNotice(plan.StagingId, succeeded ? running.Build : null,
					succeeded ? outcome.Detail : RecoveryMessage(prepared, outcome));
				if (!await show(notice, ct).ConfigureAwait(false)) {
					return false;
				}
			}
			SecureFile.WriteAllText(reported, "");
			DesktopDirectoryChanges.FlushDirectory(Path.GetDirectoryName(path)!);
		}
		if (succeeded) {
			await DesktopInstallCleanup.RemoveAsync(prepared, outcome.Backup, ct).ConfigureAwait(false);
		} else if (unused) {
			await DesktopInstallCleanup.RemoveUnusedAsync(prepared, ct).ConfigureAwait(false);
		}
		RetireReceipt(claim, path, reported);
		return true;
	}

	private sealed record RunningInstallation(DesktopInstallLayout Layout, string Root, DesktopPackageIdentity Identity);

	private static DesktopReplacementPlan? ReadPlan(Stream claim, Guid receiptId) {
		try {
			var plan = JsonSerializer.Deserialize(claim, DesktopInstallHandoffJson.Default.DesktopReplacementPlan);
			return plan?.StagingId == receiptId ? plan : null;
		} catch (JsonException) {
			return null;
		}
	}

	private static FileStream? TryClaim(string path) {
		try {
			var receipt = new FileInfo(path);
			if (!receipt.Exists) {
				return null;
			}
			DesktopInstallLayout.RequireOrdinary(receipt);
			return new FileStream(path, FileMode.Open, FileAccess.Read, OperatingSystem.IsWindows() ? FileShare.Delete : FileShare.None);
		} catch (IOException ex) when (ex is FileNotFoundException || ex.HResult is unchecked((int)0x80070020) or 11 or 35) {
			// A different usable window can already own this receipt, including in a different app process.
			return null;
		}
	}

	private static void RetireReceipt(FileStream claim, string path, string reported) {
		File.Delete(path);
		claim.Dispose();
		File.Delete(reported);
	}

	private static string RecoveryMessage(DesktopPreparedReplacement prepared, DesktopInstallOutcome outcome) {
		string detail = outcome.State switch {
			DesktopInstallState.Installing => "The desktop update was interrupted during replacement.",
			DesktopInstallState.AwaitingStartup => $"Desktop build {prepared.Plan.Target.Build} did not start. Weavie is running build {prepared.Plan.Running.Build}.",
			_ => "Weavie could not install the desktop update.",
		};
		if (outcome.Detail is { Length: > 0 } explanation) {
			detail += $" {explanation}";
		}
		if (outcome.Backup != DesktopBackupLocation.None
			&& outcome.State is DesktopInstallState.Installing or DesktopInstallState.AwaitingStartup) {
			string backup = new DesktopInstallJournal(prepared).BackupPath(outcome.Backup);
			detail += $" Check for the previous build at '{backup}' before replacing this installation.";
		}
		return detail + " Check for updates to retry, or use Manual Download.";
	}
}
