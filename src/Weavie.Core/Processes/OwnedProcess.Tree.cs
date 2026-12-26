using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using Weavie.Core.Terminal;

namespace Weavie.Core.Processes;

public sealed partial class OwnedProcess {
	private const int Esrch = 3;

	// .NET's tree kill pauses each process until it has listed its children, so a host that dies mid-walk leaves the rest
	// paused for good, holding whatever they had locked. This lists the whole tree first and pauses nothing. A child
	// started after the listing dies with its group: a fork can't slip past a signal sent to its whole group.
	private void KillTreeUnix() {
		var children = OperatingSystem.IsMacOS() ? MacChildren : LinuxChildren();
		var tree = new List<int> { Id };
		for (int i = 0; i < tree.Count; i++) tree.AddRange(children(tree[i]));
		// The runtime reaps a managed child on its own, after which its id can name another process.
		if (_managed is { HasExited: true }) tree.Remove(Id);
		int failure = 0;
		foreach (int pid in tree) {
			_ = NativeMethods.kill(-pid, NativeMethods.SIGKILL);
			if (NativeMethods.kill(pid, NativeMethods.SIGKILL) != 0 && Marshal.GetLastPInvokeError() is int error and not Esrch) failure = error;
		}
		if (failure != 0) throw new Win32Exception(failure, $"Could not kill every process in the tree of {Id}.");
	}

	private static Func<int, IEnumerable<int>> LinuxChildren() {
		var byParent = Directory.EnumerateDirectories("/proc")
			.Select(path => int.TryParse(Path.GetFileName(path), out int pid) ? (Pid: pid, Parent: LinuxParent(path)) : default)
			.Where(entry => entry.Parent > 0)
			.ToLookup(entry => entry.Parent, entry => entry.Pid);
		return pid => byParent[pid];
	}

	// The parent id follows the state, after the command name's last closing parenthesis.
	private static int LinuxParent(string directory) {
		try {
			string stat = File.ReadAllText(Path.Combine(directory, "stat"));
			return int.Parse(stat[(stat.LastIndexOf(')') + 2)..].Split(' ', 3)[1], CultureInfo.InvariantCulture);
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			return 0;
		}
	}

	private static IEnumerable<int> MacChildren(int pid) {
		int[] buffer = new int[256];
		while (true) {
			int count = proc_listchildpids(pid, buffer, buffer.Length * sizeof(int));
			if (count < 0) return [];
			if (count < buffer.Length) return buffer[..count];
			buffer = new int[buffer.Length * 2];
		}
	}

	[LibraryImport("libc")]
	private static partial int proc_listchildpids(int ppid, [Out] int[] buffer, int bufferSize);
}
