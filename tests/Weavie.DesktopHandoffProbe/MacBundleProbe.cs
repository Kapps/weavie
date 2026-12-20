using Weavie.Core.Processes;
using Weavie.Hosting.Desktop;

internal static class MacBundleProbe {
	internal static async Task VerifyAsync(string archive) {
		string root = Directory.CreateTempSubdirectory("weavie-mac-update-").FullName;
		string extracted = Directory.CreateDirectory(Path.Combine(root, "extracted")).FullName;
		var layout = new DesktopInstallLayout("osx-arm64");
		var running = new DesktopPackageIdentity("stable", "0.5.1", 3668, layout.Platform, new string('a', 40));
		try {
			string bundle;
			using (var input = File.OpenRead(archive)) {
				bundle = await new DesktopReplacementArchive(extracted, layout, () => long.MaxValue)
					.ExtractAsync(input, CancellationToken.None);
			}
			string team = await DesktopMacBundle.VerifySignerAsync(bundle, CancellationToken.None);
			await DesktopMacBundle.VerifyDistributionAsync(bundle, CancellationToken.None);
			string foreignTeam = team == "Z000000000" ? "Z111111111" : "Z000000000";
			await AssertRejectedAsync(() => DesktopPreparedReplacement.VerifyMacAsync(bundle, foreignTeam, CancellationToken.None),
				"different Developer ID team");

			string plist = Path.Combine(bundle, "Contents", "Info.plist");
			byte[] original = File.ReadAllBytes(plist);
			await RunAsync("/usr/bin/plutil", "-replace", "CFBundleIdentifier", "-string", "dev.example.foreign", plist);
			await AssertRejectedAsync(() => DesktopMacBundle.VerifyBundleIdentityAsync(bundle, CancellationToken.None),
				"unexpected bundle identifier");
			File.WriteAllBytes(plist, original);

			await CheckReadOnlyVolumeAsync(root, extracted, layout, running);
			DesktopDirectoryChanges.FlushDirectory(root);
			string asset = Path.Combine(bundle, "Contents", "Resources", "wwwroot", "index.html");
			File.AppendAllText(asset, "<!-- changed after signing -->");
			await AssertRejectedAsync(() => DesktopMacBundle.VerifySignerAsync(bundle, CancellationToken.None), "codesign");
			Console.WriteLine("Verified the final signed ZIP, foreign identity rejection, tamper rejection and read-only volume refusal.");
		} finally {
			Directory.Delete(root, recursive: true);
		}
	}

	private static async Task CheckReadOnlyVolumeAsync(string root, string extracted, DesktopInstallLayout layout,
		DesktopPackageIdentity running) {
		string image = Path.Combine(root, "mounted.dmg");
		string mount = Directory.CreateDirectory(Path.Combine(root, "mounted")).FullName;
		await RunAsync("/usr/bin/hdiutil", "create", "-quiet", "-srcfolder", extracted, "-format", "UDRO", image);
		await RunAsync("/usr/bin/hdiutil", "attach", "-readonly", "-nobrowse", "-mountpoint", mount, image);
		try {
			string executable = layout.ExecutablePath(Path.Combine(mount, layout.ArchiveRoot));
			await AssertRejectedAsync(() => {
				DesktopReplacementPreparer.CheckDestination(executable, running);
				return Task.CompletedTask;
			}, "writable folder");
			if (!File.Exists(executable) || Directory.EnumerateDirectories(mount, ".weavie-update-*").Any()) {
				throw new InvalidOperationException("An update attempt modified the mounted installation.");
			}
		} finally {
			await RunAsync("/usr/bin/hdiutil", "detach", mount);
		}
	}

	private static async Task AssertRejectedAsync(Func<Task> verify, string reason) {
		try {
			await verify();
		} catch (Exception ex) when ((ex is InvalidDataException or IOException) && ex.Message.Contains(reason, StringComparison.Ordinal)) {
			return;
		}
		throw new InvalidOperationException($"Expected macOS update verification to reject the input with '{reason}'.");
	}

	private static async Task RunAsync(string command, params string[] args) {
		var result = await ProcessCapture.RunAsync(new ProcessCaptureRequest {
			FileName = command,
			Arguments = args,
		}, CancellationToken.None);
		if (result.ExitCode != 0) {
			throw new IOException($"{command} failed: {result.StdErr}", result.StartFailure);
		}
	}
}
