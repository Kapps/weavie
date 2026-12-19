using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Weavie.Core.FileSystem;
using Weavie.Hosting.Desktop;

try {
	string executable = Environment.ProcessPath ?? throw new IOException("Missing probe executable.");
	var layout = new DesktopInstallLayout(RuntimeInformation.RuntimeIdentifier);
	if (args is [var pipe] && pipe != "hold") {
		bool relaunch;
		using (var authorized = await DesktopInstallHandoff.ReceiveAsync(pipe, executable, CancellationToken.None)) {
			relaunch = authorized.Relaunch;
		}
		Console.WriteLine($"authorized {relaunch}");
		return 0;
	}
	using var shared = DesktopInstallLock.EnterApplication(executable, layout);
	if (args is ["hold"]) {
		Console.WriteLine("holding");
		await Console.In.ReadLineAsync();
		return 0;
	}
	if (args is not [var archive, var action]) {
		throw new InvalidDataException("The probe requires an archive and an action.");
	}
	string installed = layout.FindInstalledRoot(executable);
	var running = DesktopPackageIdentity.Load(installed, "1.2.3.104", layout.Platform)!;
	var target = running with { Build = 106, Commit = new string('b', 40) };
	byte[] bytes = await File.ReadAllBytesAsync(archive);
	var releaseArchive = new DesktopReleaseArchive(10, Path.GetFileName(archive), bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)));
	var release = new DesktopReleaseCandidate(1, target, releaseArchive, new(ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty));
	var download = new DesktopDownloadedArchive(release, archive);
	using var prepared = await new DesktopReplacementPreparer().PrepareAsync(executable, running, download, CancellationToken.None);
	await using var handoff = await DesktopInstallHandoff.StartAsync(prepared, start => {
		if (PhysicalPath.IsSameOrDescendant(start.WorkingDirectory, installed)) {
			throw new IOException("The helper must start outside the installation's working directory.");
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
		action == "wrong-archive" ? download with { Path = archive + ".other" } : download, action == "restart"), CancellationToken.None);
	Console.WriteLine("committed");
	await Console.In.ReadLineAsync();
	return 0;
} catch (Exception ex) {
	Console.WriteLine("refused " + ex.Message);
	return 1;
}
