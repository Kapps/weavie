using Weavie.Core.Remote;
using Weavie.Core.Workspaces;

namespace Weavie.Hosting.Machines;

/// <summary>
/// The machines whose folders can be opened from here: the remote ones the user added and, under the name
/// <see cref="Own"/>, the one this process runs on when a runner started it.
/// </summary>
public sealed class RemoteMachines(RemoteAgentStore added, RemoteAgent? own) {
	/// <summary>The machine this process runs on.</summary>
	public const string Own = "";

	/// <summary>Raised (off the UI thread) after a machine is added or removed.</summary>
	public event Action? Changed {
		add => added.Changed += value;
		remove => added.Changed -= value;
	}

	/// <summary>Whether a runner started this process, so it can open other folders of its own machine.</summary>
	public bool HasOwn => own is not null;

	/// <summary>The names of the machines the user added, in the order they were.</summary>
	public IReadOnlyList<string> Added => [.. added.Agents.Select(agent => agent.Name)];

	/// <summary>Adds <paramref name="machine"/> once its runner has answered, replacing one of the same name.</summary>
	public async Task AddAsync(RemoteAgent machine, CancellationToken ct) {
		await new RunnerClient(machine).WorkspacesAsync(ct).ConfigureAwait(false);
		added.Add(machine);
	}

	/// <summary>Forgets <paramref name="machine"/>.</summary>
	public void Remove(string machine) => added.Remove(machine);

	/// <summary>The runner on <paramref name="machine"/>.</summary>
	public RunnerClient Runner(string machine) => Find(machine) is { } agent
		? new RunnerClient(agent)
		: throw new MachineException(NotAdded(machine));

	/// <summary>Why <paramref name="workspace"/> can't be opened from here now, or null when it can.</summary>
	public string? Problem(Workspace workspace) => workspace switch {
		Workspace.Local local when !Directory.Exists(local.Folder) => $"{local.Folder} isn't there any more.",
		Workspace.Remote remote when Find(remote.Machine) is null => NotAdded(remote.Machine),
		_ => null,
	};

	private RemoteAgent? Find(string machine) =>
		machine == Own ? own : added.Agents.Cast<RemoteAgent?>().FirstOrDefault(agent => string.Equals(agent!.Value.Name, machine, StringComparison.OrdinalIgnoreCase));

	private static string NotAdded(string machine) => machine == Own
		? "This Weavie wasn't started by a runner, so it can't open other folders."
		: $"{machine} isn't one of your remote machines. Add it again to open its folders.";
}
