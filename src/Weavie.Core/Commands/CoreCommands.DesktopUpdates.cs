namespace Weavie.Core.Commands;

public static partial class CoreCommands {
	/// <summary>Checks for updates to the user's desktop app.</summary>
	public const string CheckDesktopUpdate = "weavie.desktopUpdate.check";
	/// <summary>Downloads the currently eligible desktop update.</summary>
	public const string DownloadDesktopUpdate = "weavie.desktopUpdate.download";
	/// <summary>Opens the official download page on this device.</summary>
	public const string OpenDesktopReleasePage = "weavie.desktopUpdate.openRelease";
	/// <summary>Offers to restart the desktop app to apply its ready update.</summary>
	public const string RestartDesktopForUpdate = "weavie.desktopUpdate.restart";
	/// <summary>Offers to install an update on the desktop's next quit.</summary>
	public const string DesktopUpdateOnNextQuit = "weavie.desktopUpdate.nextQuit";
	/// <summary>Offers to enable automatic desktop updates on quit.</summary>
	public const string AlwaysInstallDesktopUpdates = "weavie.desktopUpdate.always";

	private static void RegisterDesktopUpdateCommands(CommandRegistry registry) {
		Register(CheckDesktopUpdate, "Check for Desktop Updates", "Check for updates to the Weavie desktop app on this device.");
		Register(DownloadDesktopUpdate, "Download Desktop Update", "Download the currently eligible desktop build on this device.");
		Register(OpenDesktopReleasePage, "Open Weavie Releases", "Open the official Weavie download page in the browser on this device.");
		Register(RestartDesktopForUpdate, "Restart Desktop to Update", "Show the ready desktop update for the user to confirm a restart.");
		Register(DesktopUpdateOnNextQuit, "Install Desktop Update on Next Quit", "Ask the user to install a ready desktop update on the next quit.");
		Register(AlwaysInstallDesktopUpdates, "Always Install Desktop Updates on Quit", "Ask the user to enable installation of ready desktop updates on quit.");

		void Register(string id, string title, string description) => registry.Register(new CommandDefinition {
			Id = id,
			Title = title,
			Description = description,
			RunsIn = CommandLocation.Web,
			Owner = CommandOwner.Client,
			Scope = CommandScope.Host,
			Category = "Update",
			DesktopOnly = true,
		});
	}
}
