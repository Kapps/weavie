# Armed scripts

An armed script is a shell script an agent hands to Weavie with `armScript`, to run once or on an interval with no
model. Waiting, polling and refreshing a block cost no tokens; the agent spends a turn only when the script wakes it.
The session instructions and the `armScript` and `listLibraryScripts` descriptions steer an agent here whenever it would
otherwise check on a timer with most checks finding nothing, and workflow validation warns on a stage prompt that asks
for timer-based checks.
A session owns its scripts (`HostSession.Scripts`, saved in the workspace's `armed-scripts.json`); each run is one
short shell child in the session's worktree, leading a process group of its own. The run ends when the shell exits,
and anything it left running is killed then, as on Stop or the time limit; the run reads the group's output to its
end, and a process that left the group holds it only until the run is stopped or passes its limit. An interval or
time limit is at most 4,294,967 s (about 49 days).

The engine (`ArmedScripts`, its runner, records and saved document) is the standalone `Weavie.Scripts` project, which
references nothing else in the repo. It reaches the host only through its ports: `IScriptHost` (turns, wakes,
notices), `IArmedScriptStore` (saving), `IScriptCredentials` (each run's credential), `IScriptProcess` (the child) and
`IScriptLibraryFiles` (the library's folders). Core implements them with `ArmedScriptStore`,
`RegistryScriptCredentials` (a script grant on the session's registry), `ShellScriptProcess` and
`DiskScriptLibraryFiles`, and supplies the `scripts.keptRuns` setting through `ScriptEnvironment.KeptRuns`.

```mermaid
flowchart LR
  A["Agent"] -->|"armScript"| S["ArmedScripts"]
  S -->|"each tick: grant + /bin/sh -c"| P["Script run"]
  P -->|"weavie call / weavie run"| M["Session MCP registry"]
  M -->|"updateBlock"| B["Block changes, no turn"]
  M -->|"callConnector"| C["Connector helper agent"]
  M -->|"wake"| W["One turn: Script: name"]
  W --> A
```

## The weavie CLI

A run finds `weavie` on its PATH: the only folder added is `script-bin` beside the host binary. `weavie call <tool>
[<json> | -]` calls any registry tool and prints its text result; `weavie run <command-id> [<json>]` runs a command.
Exit codes: 0 ok, 1 tool error, 2 usage, 3 Weavie unreachable or the run is over, 4 protocol error. Each run holds
its own credential (`WEAVIE_MCP_URL`, `WEAVIE_MCP_TOKEN`), minted at its start and revoked at its end. It calls over
HTTP only, and revoking it waits for the calls it made to finish.

## What a script can do

- **Direct blocks.** A block call from a script applies at once, with no turn and no tool row, and is refused while
  the conversation restarts or is not yet ready, while a rewind is staged, and once the run is over.
- **Wakes.** `weavie call wake` gives the agent one turn headed **Script: name**. A non-zero exit or a run past its
  time limit stops the script and wakes the agent with the output tail; a run still going at the next tick wakes it
  once. Wakes wait while the agent works and arrive together in one turn; they stay saved until the agent has accepted
  that turn. A wake is kept only while its script is live, and ending or replacing a script drops the wakes it left;
  once a Stop returns, none of that script's wakes is sent.
- **Re-arming.** Arming a name replaces that script without waiting; the new script's first run starts once the old
  run has ended, so a script can re-arm itself. It drops every pending wake of that name.
- **Connector calls.** `callConnector` runs one connector (MCP) tool through a small-model helper agent named by the
  `inference.*` settings and returns its result with tokens and cost, which the script's tab shows per call.
  `listConnectors` lists the connectors it reaches with no model. Both take a required `timeLimitSeconds`.

## Library

Saved scripts any session can arm by name. An entry is a folder: `SCRIPT.md`, YAML frontmatter (`description`, the
one-line `run` command, `interval`, `timeLimitSeconds`, optional `parameters`) then notes for the agent, beside the
script's files in any language. At most 64 files and 256 KB, with no symbolic links.

| Scope | Folder | |
|---|---|---|
| Personal | `~/.weavie/scripts/<name>` | every repository |
| Repository | `<worktree>/.weavie/scripts/<name>` | wins over a personal entry of the same name |

`ScriptLibrary` reads both folders at each call; an invalid entry is listed with its error and refused at arm.
`listLibraryScripts` lists them, and each conversation's instructions name the valid entries as they were when it
began (terminal Claude: when `claude` was launched), with guidance to check the library first, to save a reusable script to the personal library unasked, and to save to the repository only when asked. The agent writes
entries with its own file tools; Show Script Library opens one's `SCRIPT.md`.

`armScript` with `library` and `parameters` arms an entry: its header supplies the description and schedule unless the
arm overrides them, a missing parameter or an undeclared one is refused, and the entry's folder is copied to
`~/.weavie/workspaces/<id>/script-copies/<script id>`. Every run executes `run` from the worktree with
`WEAVIE_SCRIPT_DIR` set to that copy and one variable per parameter; parameter names exclude `PATH` and `WEAVIE_*` in
any letter case, since Windows ignores case. Editing the entry changes only later arms. The copy lives as long as the
script's record; a load deletes copies no record owns, and a run whose copy is gone fails. A library script's row, tab
and failure wake name its entry.

## Lifecycle

| Event | Scripts |
|---|---|
| Page reload, agent restart, session reload | Keep running |
| Worker restart, auto-update | Re-armed from disk; an overdue script runs once at load |
| Unload | Asks "Pause scripts?"; from that check nothing can be armed until the unload ends; paused scripts resume on load |
| `/clear` | All end, with their pending wakes |
| Rewind | Those armed in the dropped turns end, and their pending wakes are dropped; an arm from a dropped turn still in flight is refused |
| Delete | Their saved file is deleted |

The Background Work roster lists each script with its schedule and a Stop icon; a row opens the script's tab with its
description, text and kept runs (output, calls, wakes). Weavie keeps every live script and the `scripts.keptRuns` most
recent ended ones. Stop Script from the palette asks which live script to stop; Show Scripts lists ended ones too.
While a script is live (armed or running) and nothing else is pending, the idle session rests on Watching: the session
list shows it under Working as background work, and an open workflow stage reads "watching in background". The turn that
arms the first live script ends quietly; a later turn, one a script woke or one the user sent, raises turn-complete and
shows Finished until seen. Watching never holds an update, since a
script can run for days and survives the restart. A stopped, failed or finished script leaves the session Idle.

## Known limits

- On Windows, a process the script starts in the moment before the run joins its job object can outlive Stop.

See the [armed scripts design](../specs/token-free-waiting/design.md), the
[connector command design](../specs/token-free-waiting/connector.md) and the
[script library design](../specs/armed-script-library/design.md).

## Workspace launcher source

For a direct launcher such as `exec python3 -I "./ops/deploy watch.py"`, the script tab links to its read-only
entry file at arm time and beside each retained run. **Changed since armed** compares that run's capture to the
arm-time version. Opening a run shows its literal output, exit code, calls and wakes alongside the captured source.

Weavie reads the named workspace file at arm time and immediately before launch. The original command runs from
the worktree. The archive keeps one copy of each distinct version, including the original encoding and any byte-order mark.
Lowering `scripts.keptRuns` trims history for running and ended scripts. Each baseline stays with its script. Other
versions stay while a retained run references them. An unreadable, missing or non-regular file shows **Source unavailable**
for that capture. The shell still reports its own result.

Recognition covers literal paths invoked directly or as the file operand of a supported interpreter. Shell
pipelines, computed paths, interpreter modules and imports have no inferred entry file.
