# Armed scripts

An armed script is a shell script an agent hands to Weavie with `armScript`, to run once or on an interval with no
model. Waiting, polling and refreshing a block cost no tokens; the agent spends a turn only when the script wakes it.
A session owns its scripts (`HostSession.Scripts`, saved in the workspace's `armed-scripts.json`); each run is one
short shell child in the session's worktree, leading a process group of its own. The run ends when the shell exits,
and anything it left running is killed then, as on Stop or the time limit; the run reads the group's output to its
end, and a process that left the group holds it only until the run is stopped or passes its limit. An interval or
time limit is at most 4,294,967 s (about 49 days).

The engine (`ArmedScripts`, its runner, records and saved document) is the standalone `Weavie.Scripts` project, which
references nothing else in the repo. It reaches the host only through its ports: `IScriptHost` (turns, wakes,
notices), `IArmedScriptStore` (saving), `IScriptCredentials` (each run's credential) and `IScriptProcess` (the child).
Core implements them with `ArmedScriptStore`, `RegistryScriptCredentials` (a script grant on the session's registry)
and `ShellScriptProcess`, and supplies the `scripts.keptRuns` setting through `ScriptEnvironment.KeptRuns`.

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
Scripts never make the session Waiting or hold an update. While one is live, an open workflow stage whose agent is idle
reads "watching in background", not "waiting on you".

## Known limits

- On Windows, a process the script starts in the moment before the run joins its job object can outlive Stop.

See the [armed scripts design](../specs/token-free-waiting/design.md) and the
[connector command design](../specs/token-free-waiting/connector.md).
