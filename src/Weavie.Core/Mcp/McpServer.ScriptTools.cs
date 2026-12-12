using System.Globalization;
using System.Text.Json;
using Weavie.Core.Json;
using Weavie.Scripts;

namespace Weavie.Core.Mcp;

// armScript / listScripts / wake: scripts Weavie runs with no model, and the wake a script sends the agent.
// See docs/specs/token-free-waiting/design.md.
public sealed partial class McpServer {
	private const string ArmScriptTool = "armScript";
	private const string ListScriptsTool = "listScripts";
	private const string WakeTool = "wake";
	private const string ListLibraryScriptsTool = "listLibraryScripts";

	private const string ScriptToolEntries =
		$$$$"""
          {"name":"{{{{ArmScriptTool}}}}","description":"Arm a shell script that Weavie runs once, or every 'interval' seconds measured from each run's start, with no model: running it, and calling Weavie's tools from it, uses no tokens. Use it whenever you would otherwise check something on a timer and most checks would find nothing: the script polls, and wakes you only when there is news. It runs with /bin/sh -c (a .cmd file on Windows) in this session's worktree, with stdin closed and the 'weavie' command on its PATH. 'weavie call <tool> [<json> | -]' calls any Weavie tool, with '-' reading the arguments from stdin and {} by default; 'weavie run <command-id> [<json>]' runs a Weavie command. Each prints the tool's text result and exits 0 on success, 1 when the tool returned an error (its text on stderr), 2 for bad usage or invalid JSON, 3 when Weavie can't be reached or the run is over, and 4 for a protocol error. A block changed with 'weavie call updateBlock' changes with no turn; 'weavie call wake' with {\"text\":\"…\"} gives you a turn. A run ends when its shell exits, and anything it started that is still running is killed then, as on a stop or the time limit. A non-zero exit, or a run passing 'timeLimitSeconds', stops the script and wakes you with its output. A run still going at the next tick skips that tick and wakes you once. Arming a name that is already armed replaces that script. The user sees the name on a row and opens it to read the description, the script, and each run's output and calls. For a direct workspace launcher, the tab also shows the entry file at arm time and at the start of each retained run. Weavie keeps the last 64 KB of output of each of the most recent runs (setting scripts.keptRuns). A script is at most 64 KB. Before writing a script, check the script library with listLibraryScripts: to arm an entry, pass 'library' with its name and 'parameters' in place of 'script'; its description, interval and time limit default to the entry's. Each arm of an entry runs a copy of it taken now.","inputSchema":{"type":"object","properties":{"name":{"type":"string","description":"A short name, shown on the script's row."},"description":{"type":"string","description":"What the script is for, shown in its tab. Required with 'script'."},"script":{"type":"string","description":"The shell text Weavie runs; Weavie keeps its own copy. Give this or 'library'."},"library":{"type":"string","description":"The name of a script library entry to arm, from listLibraryScripts. Give this or 'script'."},"parameters":{"type":"object","additionalProperties":{"type":["string","number","boolean"]},"description":"With 'library': the entry's parameter values by name."},"interval":{"type":["integer","string"],"description":"Seconds between run starts, at least 1, or \"once\". Required with 'script'."},"timeLimitSeconds":{"type":"integer","minimum":1,"description":"How long one run may take before it is killed and the script fails. Required with 'script'."}},"required":["name"]}},
          {"name":"{{{{ListScriptsTool}}}}","description":"List this session's armed scripts: each one's id, name, state (armed, running, failed, stopped, done), interval, time limit, why it failed, next run, the library entry and parameter values it was armed with, and its last run's outcome, exit code and output.","inputSchema":{"type":"object","properties":{}},"annotations":{"readOnlyHint":true}},
          {"name":"{{{{ListLibraryScriptsTool}}}}","description":"List the script library: saved scripts any session can arm by name. Check it whenever you are about to poll something, before writing a script of your own. Each entry is a folder in the personal or the repository folder, both returned here; a repository entry shadows a personal one of the same name. An entry holds SCRIPT.md and the script's files in any language, at most 64 files and 256 KB, with no symbolic links. SCRIPT.md starts with YAML frontmatter: 'description' (one line, at most 200 characters), 'run' (the one-line shell command each run executes, e.g. python3 \"$WEAVIE_SCRIPT_DIR/watch.py\"), 'interval' (seconds, or once), 'timeLimitSeconds', and optional 'parameters' (name: {description, default}; a parameter with no default must be given when armed; each reaches the run as an environment variable). After the frontmatter come notes for the agent: read them from SCRIPT.md at the entry's path before arming it. Write or change an entry with your normal file tools. An invalid entry is listed with its error.","inputSchema":{"type":"object","properties":{}},"annotations":{"readOnlyHint":true}},
          {"name":"{{{{WakeTool}}}}","description":"Wake the agent with 'text' as one new turn headed with the script's name. Only an armed script can call it, as 'weavie call wake'. A wake is one full turn on the session's model: cheap within an hour of the agent's last turn, far dearer after. Wakes queued while the agent is busy arrive together in one turn.","inputSchema":{"type":"object","properties":{"text":{"type":"string","description":"What the agent is told."}},"required":["text"]}}
        """;

	private async Task HandleArmScriptAsync(IMcpResponder responder, JsonElement args, string? idRaw, CancellationToken ct) {
		ArmedScript armed;
		try {
			armed = await (Has(args, "library") ? ArmFromLibraryAsync(args, ct) : ArmInlineAsync(args, ct)).ConfigureAwait(false);
		} catch (ScriptException ex) {
			await SendToolErrorAsync(responder, idRaw, ex.Message, ct).ConfigureAwait(false);
			return;
		}
		string schedule = armed.IntervalSeconds is { } every ? $"every {every} s" : "once";
		string from = armed.Library is { } source ? $" from library entry '{source.Entry}' ({source.Scope.Name()})" : "";
		await SendToolTextAsync(responder, idRaw,
			$"Armed script '{armed.Name}' (id {armed.Id}){from}: it runs {schedule}, starting now, each run limited to {armed.TimeLimitSeconds} s.", ct).ConfigureAwait(false);
	}

	private Task<ArmedScript> ArmInlineAsync(JsonElement args, CancellationToken ct) {
		if (!Has(args, "script")) throw new ScriptException("armScript takes 'script' (shell text) or 'library' (a library entry's name). Nothing was armed.");
		if (Has(args, "parameters")) throw new ScriptException("'parameters' belong to a library entry: arm one with 'library'. Nothing was armed.");
		if (Interval(args) is not { } interval || Seconds(args, "timeLimitSeconds") is not { } limit) {
			throw new ScriptException("armScript with 'script' requires 'name', 'description', 'script', 'interval' (whole seconds, or \"once\") and 'timeLimitSeconds'.");
		}
		return _scripts.ArmAsync(new ScriptArming(
			args.GetStringOrEmpty("name"), args.GetStringOrEmpty("description"), args.GetStringOrEmpty("script"), interval.Seconds, limit), ct);
	}

	private Task<ArmedScript> ArmFromLibraryAsync(JsonElement args, CancellationToken ct) {
		if (Has(args, "script")) throw new ScriptException("armScript takes 'script' or 'library', not both. Nothing was armed.");
		var interval = Has(args, "interval")
			? Interval(args) ?? throw new ScriptException("'interval' must be a whole number of seconds, or \"once\". Nothing was armed.")
			: (ScriptInterval?)null;
		long? limit = Has(args, "timeLimitSeconds")
			? Seconds(args, "timeLimitSeconds") ?? throw new ScriptException("'timeLimitSeconds' must be a whole number of seconds. Nothing was armed.")
			: null;
		return _scripts.ArmFromLibraryAsync(new LibraryScriptArming(
			args.GetStringOrEmpty("name"), args.GetStringOrEmpty("library"), Parameters(args), args.GetStringOrNull("description"), interval, limit), ct);
	}

	private static bool Has(JsonElement args, string name) =>
		args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null;

	private static ScriptInterval? Interval(JsonElement args) =>
		args.GetStringOrNull("interval") == "once" ? new ScriptInterval(null) : Seconds(args, "interval") is { } seconds ? new ScriptInterval(seconds) : null;

	// Each value as the text a run reads: a string as given, a number as written, a boolean as true or false.
	private static Dictionary<string, string> Parameters(JsonElement args) {
		if (!Has(args, "parameters")) return [];
		var parameters = args.GetProperty("parameters");
		if (parameters.ValueKind != JsonValueKind.Object) throw new ScriptException("'parameters' must be an object of values by name. Nothing was armed.");
		var values = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var property in parameters.EnumerateObject()) {
			string value = property.Value.ValueKind switch {
				JsonValueKind.String => property.Value.GetString()!,
				JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => property.Value.GetRawText(),
				_ => throw new ScriptException($"Parameter '{property.Name}' must be a string, number or boolean. Nothing was armed."),
			};
			if (!values.TryAdd(property.Name, value)) throw new ScriptException($"Parameter '{property.Name}' is given twice. Nothing was armed.");
		}
		return values;
	}

	// A whole number of seconds; embedded agents may send a number as a string.
	private static long? Seconds(JsonElement args, string name) {
		if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value)) return null;
		if (value.ValueKind == JsonValueKind.Number) return value.TryGetInt64(out long number) ? number : null;
		return value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out long parsed)
			? parsed
			: null;
	}

	private string ListScriptsJson() => JsonWrite.Object(writer => {
		writer.WriteStartArray("scripts");
		foreach (var script in _scripts.Snapshot()) {
			writer.WriteStartObject();
			writer.WriteString("id", script.Id);
			writer.WriteString("name", script.Name);
			writer.WriteString("description", script.Description);
			writer.WriteString("state", JsonNamingPolicy.CamelCase.ConvertName(script.State.ToString()));
			if (script.IntervalSeconds is { } interval) writer.WriteNumber("interval", interval);
			else writer.WriteString("interval", "once");
			writer.WriteNumber("timeLimitSeconds", script.TimeLimitSeconds);
			if (script.Failure is { } failure) writer.WriteString("failure", failure);
			if (script.NextRun is { } next) writer.WriteString("nextRun", next);
			if (script.Library is { } source) {
				writer.WriteStartObject("library");
				writer.WriteString("name", source.Entry);
				writer.WriteString("scope", source.Scope.Name());
				writer.WriteString("path", source.Path);
				writer.WriteEndObject();
				writer.WriteStartObject("parameters");
				foreach (var (parameter, value) in source.Parameters) writer.WriteString(parameter, value);
				writer.WriteEndObject();
			}
			if (script.Runs.Count > 0 && script.Runs[^1] is var last) {
				writer.WriteStartObject("lastRun");
				writer.WriteString("started", last.Started);
				if (last.Outcome is { } outcome) writer.WriteString("outcome", JsonNamingPolicy.CamelCase.ConvertName(outcome.ToString()));
				if (last.ExitCode is { } exit) writer.WriteNumber("exitCode", exit);
				writer.WriteString("output", last.Output);
				if (last.DroppedBytes > 0) writer.WriteNumber("droppedBytes", last.DroppedBytes);
				writer.WriteEndObject();
			}
			writer.WriteEndObject();
		}
		writer.WriteEndArray();
	});

	// The library's JSON, or why a library folder couldn't be read.
	private bool TryListLibraryScripts(out string text) {
		IReadOnlyList<ScriptLibraryEntry> entries;
		try {
			entries = _scripts.Library.List();
		} catch (ScriptException ex) {
			text = ex.Message;
			return false;
		}
		text = ListLibraryScriptsJson(entries);
		return true;
	}

	private string ListLibraryScriptsJson(IReadOnlyList<ScriptLibraryEntry> entries) => JsonWrite.Object(writer => {
		var library = _scripts.Library;
		writer.WriteStartObject("folders");
		writer.WriteString("personal", library.PersonalFolder);
		writer.WriteString("repository", library.RepositoryFolder);
		writer.WriteEndObject();
		writer.WriteStartArray("entries");
		foreach (var entry in entries) {
			writer.WriteStartObject();
			writer.WriteString("name", entry.Name);
			writer.WriteString("scope", entry.Scope.Name());
			writer.WriteString("path", entry.Path);
			if (entry.ShadowedBy is { } shadowedBy) writer.WriteString("shadowedBy", shadowedBy.Name());
			if (entry is ScriptLibraryEntry.Valid { Header: var header }) {
				writer.WriteString("description", header.Description);
				writer.WriteString("run", header.Run);
				if (header.IntervalSeconds is { } interval) writer.WriteNumber("interval", interval);
				else writer.WriteString("interval", "once");
				writer.WriteNumber("timeLimitSeconds", header.TimeLimitSeconds);
				writer.WriteStartArray("parameters");
				foreach (var parameter in header.Parameters) {
					writer.WriteStartObject();
					writer.WriteString("name", parameter.Name);
					writer.WriteString("description", parameter.Description);
					if (parameter.Default is { } fallback) writer.WriteString("default", fallback);
					writer.WriteEndObject();
				}
				writer.WriteEndArray();
			} else if (entry is ScriptLibraryEntry.Invalid invalid) {
				writer.WriteString("error", invalid.Error);
			}
			writer.WriteEndObject();
		}
		writer.WriteEndArray();
	});

	private static async Task HandleWakeAsync(IMcpResponder responder, JsonElement args, string? idRaw, InflightCall call, CancellationToken ct) {
		string text = args.GetStringOrEmpty("text");
		if (text.Trim().Length == 0) {
			await SendToolErrorAsync(responder, idRaw, "wake requires 'text'.", ct).ConfigureAwait(false);
			return;
		}
		await (call.Calls.Wake(text)
			? SendToolTextAsync(responder, idRaw, "The agent is woken with this text once it can take a turn.", ct)
			: SendToolErrorAsync(responder, idRaw, "This script is no longer live, so the agent was not woken.", ct)).ConfigureAwait(false);
	}
}
