using Weavie.Core.Workspaces;
using Weavie.Hosting;
using Weavie.Hosting.Desktop;

namespace Weavie.Linux;

// Opening workspaces: from a window's own menu, from this launch, and from the later launches handed over to it.
internal sealed partial class LinuxApp {
	/// <summary>Opens what this launch was asked to, or the last workspace, or the home screen.</summary>
	internal void Start(IReadOnlyList<string> paths) {
		Take(Launch.Read(paths, string.Empty));
		if (_instance is { Problem: { Length: > 0 } problem }) {
			Tell("error", "Folders opened from the file manager won't reach this Weavie", problem);
		}
	}

	/// <summary>Opens what a later launch was asked to; declined while the app is quitting. Any thread.</summary>
	internal Task<HandoffReply> TakeAsync(HandoffRequest request, CancellationToken ct) {
		var launch = Launch.Read(request.Paths, request.ActivationToken);
		return Ui.InvokeAsync(() => Task.FromResult(new HandoffReply(Take(launch), string.Empty)), ct);
	}

	/// <summary>Shows <paramref name="workspace"/>: the window that has it open, or a new one.</summary>
	internal void Open(Workspace workspace) => Open(workspace, file: null, string.Empty);

	private bool Take(Launch launch) {
		if (_quitting) {
			return false;
		}

		foreach (var (path, toplevel) in launch.Paths) {
			string[] folders = [.. Workspaces.Select(window => window.Workspace).OfType<Workspace.Local>().Select(local => local.Folder)];
			var target = OpenTargetResolver.Resolve(path, folders, toplevel);
			Open(new Workspace.Local(target.Root), target.File, launch.ActivationToken);
		}

		if (launch.Paths.Count == 0 && Foremost is { } window) {
			window.Activate(launch.ActivationToken);
		} else if (launch.Paths.Count == 0 && InitialWorkspace.Resolve(Services.Settings, Recents, Services.Machines) is { } last) {
			Open(last);
		}

		if (_windows.Count == 0) {
			ShowHome();
		}

		return true;
	}

	private void Open(Workspace workspace, string? file, string activationToken) {
		if (_quitting) {
			return;
		}

		var home = _windows.OfType<WelcomeWindow>().FirstOrDefault();
		if (Services.Machines.Problem(workspace) is { } problem) {
			Recents.Remove(workspace);
			home?.Refresh();
			Tell("warn", $"Couldn't open {workspace.Label}", problem);
			return;
		}

		// Matched on the identity that keys a workspace's saved state: two windows on one would overwrite each other's.
		if (_closing.FirstOrDefault(closing => closing.Key is WorkspaceWindow window && window.Workspace.Id == workspace.Id).Value is { } closing) {
			_ = OpenAfterAsync(closing, workspace, file, activationToken);
			return;
		}

		var open = Workspaces.FirstOrDefault(window => window.Shows(workspace));
		if (open is not null) {
			open.Activate(activationToken);
			MarkUsed(open);
		} else {
			try {
				open = new WorkspaceWindow(this, workspace, activationToken);
			} catch (Exception ex) {
				Log($"[weavie] opening {workspace.Label} failed: {ex}");
				Tell("error", $"Couldn't open {workspace.Label}", ex.Message);
				return;
			}

			_windows.Insert(0, open);
		}

		Recents.Add(open.Workspace);
		if (file is not null) {
			open.RevealFile(file);
		}

		if (home is not null) {
			Close(home, home: false);
		}
	}

	private async Task OpenAfterAsync(Task closing, Workspace workspace, string? file, string activationToken) {
		await closing.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
		Ui.Post(() => Open(workspace, file, activationToken));
	}

	// A launch, with the git worktree around each of its files already looked up: that runs git, so not on the main thread.
	private sealed record Launch(IReadOnlyList<(string Path, string? Toplevel)> Paths, string ActivationToken) {
		public static Launch Read(IReadOnlyList<string> paths, string activationToken) {
			// Per folder, not per file: opening several files at once is usually a selection in one folder.
			Dictionary<string, string?> toplevels = new(StringComparer.Ordinal);
			return new Launch([.. paths.Select(path => (path, Directory.Exists(path) ? null : Toplevel(path)))], activationToken);

			string? Toplevel(string file) {
				string folder = Path.GetDirectoryName(file) ?? file;
				if (!toplevels.TryGetValue(folder, out string? toplevel)) {
					toplevels[folder] = toplevel = DesktopHandoff.GitToplevel(folder);
				}

				return toplevel;
			}
		}
	}
}
