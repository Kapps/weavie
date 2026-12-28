using Weavie.Core.Remote;
using Weavie.Core.Workspaces;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting.Machines;

/// <summary>
/// The page's side of <see cref="RemoteMachines"/>: adding them, where this workspace is on one, what folders it has, and
/// opening or cloning one there. The page never talks to a runner itself, so a runner's own token stays in the host.
/// </summary>
internal sealed class MachineFeature : IDisposable {
	private readonly MessageFeatureChannel _agents;
	private readonly RemoteMachines _machines;
	private readonly IDisposable[] _handlers;

	/// <summary>Serves <paramref name="host"/>'s page, whose window is opened on what <paramref name="window"/> says.</summary>
	public MachineFeature(HostMessageBus host, RemoteMachines machines, MachineWindow window) {
		_machines = machines;
		_agents = host.Feature("remoteAgents");
		var feature = host.Feature("machines");
		_handlers = [
			_agents.HandleConcurrent("add", MessageActivity.ActionFailed("Adding a remote agent"),
				WireJson.Default.RemoteAgent, WireJson.Default.EmptyPayload, async (message, ct) => {
					await machines.AddAsync(message, ct).ConfigureAwait(false);
					return EmptyPayload.Value;
				}),
			_agents.Handle("remove", MessageActivity.ActionFailed("Removing a remote agent"), WireJson.Default.RemoteAgentName, (message, _) => {
				machines.Remove(message.Name);
				return Task.CompletedTask;
			}),
			feature.HandleConcurrent("connect", MessageActivity.Droppable("Finding the workspace on a machine"),
				WireJson.Default.ConnectRequest, WireJson.Default.MachineConnection, async (message, ct) => {
					var runner = machines.Runner(message.Machine);
					if (window.Workspace is Workspace.Remote remote && remote.Machine == message.Machine) {
						var open = await runner.OpenAsync(remote.Folder, ct).ConfigureAwait(false);
						return new(runner.AddressOf(open), open.Folder, true);
					}

					string? origin = await window.Origin(ct).ConfigureAwait(false);
					var found = origin is null ? null : await runner.FindRepoAsync(origin, message.Connected, ct).ConfigureAwait(false);
					return new(found is null ? null : runner.AddressOf(found), found?.Folder, origin is not null);
				}),
			feature.HandleConcurrent("folders", MessageActivity.Droppable("Listing a machine's folders"),
				WireJson.Default.FoldersRequest, WireJson.Default.WorkspaceFolderListing, async (message, ct) =>
					await machines.Runner(message.Machine).FoldersAsync(
						message.Path ?? Beside(message.Machine, window.Workspace), message.Match ? await window.Origin(ct).ConfigureAwait(false) : null, ct).ConfigureAwait(false)),
			feature.HandleConcurrent("open", MessageActivity.ActionFailed("Opening a folder on a machine"),
				WireJson.Default.MachineFolder, WireJson.Default.MachineWorkspace, async (message, ct) => {
					var open = await machines.Runner(message.Machine).OpenAsync(message.Folder, ct).ConfigureAwait(false);
					return new(open.Path, open.Folder, open.Origin);
				}),
			feature.HandleConcurrent("openWindow", MessageActivity.ActionFailed("Opening a folder on a machine"),
				WireJson.Default.MachineFolder, WireJson.Default.EmptyPayload, async (message, ct) => {
					var open = await machines.Runner(message.Machine).OpenAsync(message.Folder, ct).ConfigureAwait(false);
					window.Open(new Workspace.Remote(message.Machine, open.Folder, open.Origin));
					return EmptyPayload.Value;
				}),
			// Takes as long as git does on that machine.
			feature.HandleConcurrent("clone", MessageActivity.NoDeadline("Cloning the repository"),
				WireJson.Default.MachineClone, WireJson.Default.MachineWorkspace, async (message, ct) => {
					string origin = await window.Origin(ct).ConfigureAwait(false) ?? throw new MachineException("This folder has no origin to clone.");
					var open = await machines.Runner(message.Machine).CloneAsync(origin, message.Parent, ct).ConfigureAwait(false);
					return new(open.Path, open.Folder, open.Origin);
				}),
			feature.HandleConcurrent("workspaces", MessageActivity.Droppable("Listing a machine's workspaces"),
				WireJson.Default.MachineName, WireJson.Default.IReadOnlyListMachineWorkspace, (message, ct) =>
					machines.Runner(message.Machine).WorkspacesAsync(ct)),
		];
		machines.Changed += PushAgents;
	}

	// Another folder of the machine a window is on is most likely next to its own.
	private static string? Beside(string machine, Workspace workspace) =>
		machine == RemoteMachines.Own && workspace is Workspace.Local { Folder: var folder } ? Path.GetDirectoryName(folder) : null;

	/// <summary>The added machines, as a page is told of them.</summary>
	internal static IReadOnlyList<RemoteAgentName> Agents(RemoteMachines machines) => [.. machines.Added.Select(name => new RemoteAgentName(name))];

	private void PushAgents() => _agents.Publish("changed", WireJson.Default.RemoteAgentsChanged, new(Agents(_machines)));

	/// <inheritdoc/>
	public void Dispose() {
		_machines.Changed -= PushAgents;
		foreach (var handler in _handlers) handler.Dispose();
	}

	internal sealed record RemoteAgentName(string Name);

	internal sealed record RemoteAgentsChanged(IReadOnlyList<RemoteAgentName> Agents);

	internal sealed record MachineName(string Machine);

	/// <summary>Finds the window's workspace, first in <c>Connected</c>: the folder there its connection was on before, or null.</summary>
	internal sealed record ConnectRequest(string Machine, string? Connected);

	internal sealed record MachineFolder(string Machine, string Folder);

	internal sealed record MachineClone(string Machine, string Parent);

	/// <summary>Lists <c>Path</c>, or where the machine starts when null, marking the window's own repo when <c>Match</c>.</summary>
	internal sealed record FoldersRequest(string Machine, string? Path, bool Match);

	/// <summary>
	/// The window's workspace on a machine: <c>Address</c> and <c>Folder</c> are null until one there is picked, which
	/// <c>Recognisable</c> allows only for a workspace with an <c>origin</c> to know it by.
	/// </summary>
	internal sealed record MachineConnection(string? Address, string? Folder, bool Recognisable);
}

/// <summary>What the page's window is opened on.</summary>
/// <param name="Workspace">The workspace, or <see cref="Workspace.None"/> on the home screen.</param>
/// <param name="Origin">Reads the workspace's git <c>origin</c>, or null when it has none.</param>
/// <param name="Open">Shows another workspace in a window of its own.</param>
internal sealed record MachineWindow(Workspace Workspace, Func<CancellationToken, Task<string?>> Origin, Action<Workspace> Open);
