using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Weavie.Core.FileSystem;
using Weavie.Core.Processes;
using Weavie.Hosting.Desktop;

try {
	if (OperatingSystem.IsMacOS() && args is ["mac-bundle", var signedArchive]) {
		await MacBundleProbe.VerifyAsync(signedArchive);
		return 0;
	}
	string executable = Environment.ProcessPath ?? throw new IOException("Missing probe executable.");
	var layout = new DesktopInstallLayout(RuntimeInformation.RuntimeIdentifier);
	if (OperatingSystem.IsWindows() && args is ["windows-preflight"]) {
		string root = layout.FindInstalledRoot(executable);
		var package = DesktopPackageIdentity.Load(root, "1.2.3.104", layout.Platform)!;
		try {
			DesktopReplacementPreparer.CheckDestination(executable, package);
			Console.WriteLine("writable");
		} catch (DesktopInstallBlockedException ex) {
			Console.WriteLine($"blocked {ex.Recovery.Destination}");
		}
		return 0;
	}
	string? nativeResults = null;
	if (OperatingSystem.IsWindows() && args is ["windows-update", var windowsArchive, var windowsAction, var results]) {
		nativeResults = results;
		args = [windowsArchive, windowsAction];
	}
	if (args is [var pipe] && pipe != "hold") {
		bool relaunch;
		var receipts = new DesktopInstallReceipts(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(executable))!, "test receipts"));
		using (var authorized = await DesktopInstallHandoff.ReceiveAsync(pipe, executable, receipts, CancellationToken.None)) {
			relaunch = authorized.RelaunchDirectory is not null;
		}
		Console.WriteLine($"authorized {relaunch}");
		return 0;
	}
	using var shared = DesktopInstallLock.EnterApplication(executable, layout);
	string installed = layout.FindInstalledRoot(executable);
	if (args.Length == 0 && OperatingSystem.IsWindows()) {
		string output = File.ReadAllText(Path.Combine(installed, "launch-evidence.txt"));
		using var current = Process.GetCurrentProcess();
		using var identity = WindowsIdentity.GetCurrent();
		File.AppendAllLines(output, [File.ReadAllText(Path.Combine(installed, layout.StampPath)).Trim(),
			executable, Environment.CurrentDirectory, current.SessionId.ToString(System.Globalization.CultureInfo.InvariantCulture),
			current.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), identity.User!.Value]);
		return 0;
	}
	if (args is ["hold"]) {
		Console.WriteLine("holding");
		await Console.In.ReadLineAsync();
		return 0;
	}
	if (args is not [var archive, var action]) {
		throw new InvalidDataException("The probe requires an archive and an action.");
	}
	var running = DesktopPackageIdentity.Load(installed, "1.2.3.104", layout.Platform)!;
	var target = running with { Build = 106, Commit = new string('b', 40) };
	byte[] bytes = await File.ReadAllBytesAsync(archive);
	var releaseArchive = new DesktopReleaseArchive(10, Path.GetFileName(archive), bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)));
	var manifest = new DesktopReleaseManifest(target.Channel, target.Version, target.Build, target.Commit,
		[new(target.Platform, releaseArchive.Name, releaseArchive.Size, releaseArchive.Sha256)]) {
		History = JsonSerializer.SerializeToElement([], DesktopReleaseJson.Default.DesktopHistoryEntryArray),
	};
	byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, DesktopReleaseJson.Default.DesktopReleaseManifest);
	var release = new DesktopReleaseCandidate(1, target, releaseArchive, new(manifestBytes, SHA256.HashData(manifestBytes), VerifyFixtureProofAsync));
	var download = new DesktopDownloadedArchive(release, archive);
	var job = nativeResults is null ? null : WindowsJob.Create();
	using var ordinaryChild = job is null ? null : StartOrdinaryChild(job, nativeResults!);
	using var prepared = await new DesktopReplacementPreparer().PrepareAsync(executable, running, download, CancellationToken.None);
	await using var handoff = await DesktopInstallHandoff.StartAsync(prepared, start => {
		if (PhysicalPath.IsSameOrDescendant(start.WorkingDirectory, installed)) {
			throw new IOException("The helper must start outside the installation's working directory.");
		}
		if (OperatingSystem.IsWindows() && job is not null) {
			var child = DesktopWindowsUpdaterProcess.Start(start, job);
			try {
				File.WriteAllText(Path.Combine(nativeResults!, "updater-child.txt"),
					child.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
				return child;
			} catch {
				child.Dispose();
				throw;
			}
		}
		string staging = Path.GetDirectoryName(start.FileName)!;
		foreach (string file in Directory.EnumerateFiles(installed)) {
			if (Path.GetExtension(file) is ".json" or ".dll") {
				File.Copy(file, Path.Combine(staging, Path.GetFileName(file)));
			}
		}
		return Process.Start(start) ?? throw new IOException("Unable to launch the probe helper.");
	}, CancellationToken.None);
	Console.WriteLine("ready");
	await Console.In.ReadLineAsync();
	await handoff.CommitAsync(new DesktopInstallDecision(
		action == "wrong-archive" ? new DesktopDownloadedArchive(download.Release, archive + ".other") : download, action == "restart"), CancellationToken.None);
	Console.WriteLine("committed");
	await Console.In.ReadLineAsync();
	return 0;
} catch (Exception ex) {
	Console.WriteLine("refused " + ex.Message);
	return 1;
}

static async Task VerifyFixtureProofAsync(ReadOnlyMemory<byte> bytes, Stream proof, CancellationToken ct) {
	using var supplied = new MemoryStream();
	await proof.CopyToAsync(supplied, ct);
	if (!SHA256.HashData(bytes.Span).AsSpan().SequenceEqual(supplied.ToArray())) {
		throw new InvalidDataException("Incorrect probe proof.");
	}
}

static Process StartOrdinaryChild(WindowsJob job, string results) {
	job.AssignCurrentProcess();
	var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")) {
		UseShellExecute = false,
		CreateNoWindow = true,
		WorkingDirectory = Environment.SystemDirectory,
	};
	foreach (string argument in new[] { "-NoProfile", "-Command", "Start-Sleep -Seconds 600" }) {
		start.ArgumentList.Add(argument);
	}
	var child = Process.Start(start) ?? throw new IOException("Could not launch the ordinary job child.");
	if (!job.Contains(child.Handle)) {
		using (child) child.Kill();
		throw new IOException("The ordinary child did not inherit the process job.");
	}
	File.WriteAllText(Path.Combine(results, "ordinary-child.txt"), child.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
	return child;
}
