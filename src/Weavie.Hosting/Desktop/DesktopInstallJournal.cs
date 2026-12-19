using System.Text.Json;
using System.Text.Json.Serialization;
using Weavie.Core.FileSystem;

namespace Weavie.Hosting.Desktop;

internal enum DesktopInstallState {
	Installing,
	AwaitingStartup,
	Deferred,
	Failed,
	Restored,
	RecoveryRequired,
}

internal enum DesktopBackupLocation {
	None,
	StagedTree,
	Sibling,
}

internal sealed record DesktopInstallOutcome(string InstallName, DesktopReplacementPlan Plan, DesktopInstallState State,
	DesktopBackupLocation Backup, string? Detail);

/// <summary>Records intent and outcome in the private staging directory, outside both package trees.</summary>
internal sealed class DesktopInstallJournal(DesktopPreparedReplacement prepared) {
	internal const string FileName = "install-outcome.json";
	internal string InstallParent { get; } = Path.GetDirectoryName(prepared.InstalledRoot)!;

	internal DesktopInstallOutcome Record(DesktopInstallState state, DesktopBackupLocation backup, string? detail, bool first) {
		string staging = prepared.StagingRoot;
		DesktopInstallLayout.RequireOrdinary(new DirectoryInfo(staging));
		string path = Path.Combine(staging, FileName);
		string temporary = Path.Combine(staging, $".outcome-{Guid.NewGuid():N}.tmp");
		var outcome = new DesktopInstallOutcome(Path.GetFileName(prepared.InstalledRoot), prepared.Plan, state, backup, detail);
		DesktopDirectoryChanges.FlushDirectory(InstallParent);
		DesktopDirectoryChanges.FlushDirectory(staging);
		var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
		try {
			using (file) {
				JsonSerializer.Serialize(file, outcome, DesktopInstallOutcomeJson.Default.DesktopInstallOutcome);
				file.Flush(flushToDisk: true);
			}
			DesktopDirectoryChanges.PublishRecord(temporary, path, overwrite: !first);
		} finally {
			File.Delete(temporary);
		}
		DesktopDirectoryChanges.FlushDirectory(staging);
		return outcome;
	}

	internal string BackupPath(DesktopBackupLocation backup) => backup switch {
		DesktopBackupLocation.StagedTree => prepared.ReplacementRoot,
		DesktopBackupLocation.Sibling => Path.Combine(InstallParent,
			$".weavie-backup-{prepared.Plan.StagingId:N}{(prepared.Layout.IsMac ? ".app" : "")}"),
		_ => throw new InvalidOperationException("This desktop install attempt has no backup path."),
	};

	internal static DesktopInstallOutcome Read(string staging) {
		DesktopInstallLayout.RequireOrdinary(new DirectoryInfo(staging));
		DesktopInstallLayout.RequireOrdinary(new FileInfo(Path.Combine(staging, FileName)));
		using var stream = SecureFile.OpenRegularRead(staging, FileName);
		return JsonSerializer.Deserialize(stream, DesktopInstallOutcomeJson.Default.DesktopInstallOutcome)
			?? throw new InvalidDataException("The desktop install outcome is missing.");
	}
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectRequiredConstructorParameters = true,
	RespectNullableAnnotations = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
	AllowDuplicateProperties = false, UseStringEnumConverter = true)]
[JsonSerializable(typeof(DesktopInstallOutcome))]
internal sealed partial class DesktopInstallOutcomeJson : JsonSerializerContext;
