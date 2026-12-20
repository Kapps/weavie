using System.ComponentModel;
using Weavie.Hosting;
using Weavie.Hosting.Desktop;
using Weavie.Win.Hosting;
using Weavie.Win.Terminal;

namespace Weavie.Win;

internal static class Program {
	[STAThread]
	private static int Main(string[] args) {
		// Headless ConPTY self-check (no UI); see PtySmoke.
		if (args.Length > 0 && string.Equals(args[0], "--pty-smoke", StringComparison.Ordinal)) {
			return PtySmoke.Run();
		}

		// Reap every spawned child if the host dies by any means; after the smoke branch so the helper invocation
		// doesn't enroll claude's tree. See ChildProcessJob.
		ChildProcessJob.Install();

		ApplicationConfiguration.Initialize();
		string executable = Environment.ProcessPath ?? throw new IOException("The Windows desktop executable could not be located.");
		var package = HostServices.ReadDesktopPackage(AppContext.BaseDirectory);
		DesktopInstallLock? lease;
		try {
			lease = package is null ? null : DesktopInstallLock.EnterApplication(executable, new DesktopInstallLayout(package.Platform));
		} catch (DesktopInstallationBusyException ex) {
			ShowUpdateError(ex.Message);
			return 1;
		}
		using var applicationLease = lease;
		var app = new AppController(package);
		using (app) {
			Application.Run(app);
		}
		try {
			app.CompleteCleanExitAsync(executable).GetAwaiter().GetResult();
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or Win32Exception) {
			ShowUpdateError(DesktopInstallRecovery.ForQuitFailure(ex));
			return 1;
		}
		return 0;
	}

	private static void ShowUpdateError(string message) =>
		MessageBox.Show(message, "Weavie Desktop Update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
}
