using System.Globalization;
using System.Runtime.InteropServices;
using Weavie.Core.Terminal;

namespace Weavie.Core.Processes;

public sealed partial class OwnedProcess {
	// .NET's tree kill pauses each process until it has listed its children, so a host that dies mid-walk leaves the rest
	// paused for good, holding whatever they had locked. This lists the whole tree first and pauses nothing.
	private void KillTreeUnix() {
		var children = OperatingSystem.IsMacOS() ? MacChildren : LinuxChildren();
		var tree = new List<int> { Id };
		for (int i = 0; i < tree.Count; i++) tree.AddRange(children(tree[i]));
		foreach (int pid in tree) NativeMethods.kill(pid, NativeMethods.SIGKILL);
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
		} catch (IOException) {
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
