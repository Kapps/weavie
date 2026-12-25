using Weavie.Core.Configuration;
using Weavie.Core.Workspaces;
using Weavie.Hosting.Machines;

namespace Weavie.Hosting;

/// <summary>
/// The single source of truth every GUI host shares for "what to open on launch": the most-recently-opened
/// workspace if it can still be opened, else the explicitly-set <c>workspace</c> setting if it does, else <c>null</c> —
/// the empty state, which shows the welcome screen. Never the home directory: an unset workspace is no workspace.
/// </summary>
public static class InitialWorkspace {
	/// <summary>Resolves the launch workspace, or <c>null</c> when there is none (show the welcome screen).</summary>
	public static Workspace? Resolve(SettingsStore settings, RecentWorkspaces recents, RemoteMachines machines) {
		ArgumentNullException.ThrowIfNull(settings);
		ArgumentNullException.ThrowIfNull(recents);
		ArgumentNullException.ThrowIfNull(machines);

		if (recents.LastOpened is { } last && machines.Problem(last) is null) {
			return last;
		}

		string? configured = settings.GetString(CoreSettings.Workspace);
		return !string.IsNullOrEmpty(configured) && Directory.Exists(configured) ? new Workspace.Local(configured) : null;
	}
}
