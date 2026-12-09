using System.Text;

namespace Weavie.Scripts;

// Only literal, single-command launchers identify an entry file. Never interpret shell text to discover source.
internal static class ScriptLauncher {
	internal static string? EntryPath(string command, string root) {
		var words = LiteralWords(command.Trim());
		if (words.Count == 0) return null;
		int i = words[0] == "exec" && !OperatingSystem.IsWindows() ? 1 : 0;
		if (i >= words.Count) return null;
		string program = words[i++];
		string interpreter = Path.GetFileName(program);
		if (OperatingSystem.IsWindows()) {
			interpreter = interpreter.ToLowerInvariant();
			if (interpreter.EndsWith(".exe", StringComparison.Ordinal)) interpreter = interpreter[..^4];
		}
		bool python = interpreter is "python" or "python3" || interpreter.StartsWith("python3.", StringComparison.Ordinal)
			&& int.TryParse(interpreter.AsSpan(8), out _);
		string path;
		if (python || interpreter is "sh" or "bash" or "zsh" or "node" or "ruby" or "perl") {
			while (i < words.Count && words[i].StartsWith('-')) {
				string flag = words[i++];
				if (flag == "--") break;
				string switches = python ? "IbBdEOPqsSuvx" : interpreter is "sh" or "bash" or "zsh" ? "eux" : "";
				if (flag.Length < 2 || !flag.Skip(1).All(switches.Contains)) return null;
			}
			if (i == words.Count || words[i] is "" or "-") return null;
			path = words[i];
		} else {
			if (!program.Contains(Path.DirectorySeparatorChar) && !program.Contains(Path.AltDirectorySeparatorChar)) return null;
			path = program;
		}
		// Collapsing ".." before resolving a symlink can identify a different file than the shell opened.
		if (path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]).Contains("..", StringComparer.Ordinal)) return null;
		try {
			string relative = Path.GetRelativePath(root, Path.GetFullPath(path, Path.GetFullPath(root)));
			return relative is "." or ".." || Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
				? null : relative.Replace(Path.DirectorySeparatorChar, '/');
		} catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) {
			return null;
		}
	}

	private static List<string> LiteralWords(string command) {
		bool windows = OperatingSystem.IsWindows();
		List<string> words = [];
		var word = new StringBuilder();
		char quote = '\0';
		bool started = false;
		for (int i = 0; i < command.Length; i++) {
			char c = command[i];
			if (c is '\n' or '\r' or '\0' || windows && c is '%' or '!' or '^') return [];
			if (quote == '\0' && c is ' ' or '\t') {
				if (started) words.Add(word.ToString());
				word.Clear();
				started = false;
				continue;
			}
			started = true;
			if (quote == '\0' && (c == '"' || !windows && c == '\'')) quote = c;
			else if (c == quote) quote = '\0';
			else if (!windows && quote != '\'' && c == '\\') {
				if (++i == command.Length || command[i] is '\r' or '\n') return [];
				if (quote == '"' && command[i] is not ('"' or '\\' or '$' or '`')) word.Append('\\');
				word.Append(command[i]);
			} else {
				if (quote == '\0' && "|&;<>()*?[]{}~#".Contains(c) || !windows && quote != '\'' && c is '$' or '`') return [];
				word.Append(c);
			}
		}
		if (quote != '\0') return [];
		if (started) words.Add(word.ToString());
		return words;
	}
}
