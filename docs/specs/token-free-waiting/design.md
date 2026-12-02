# Armed scripts: build design

Status: built. Covers layers 1 and 2 of the [brief](brief.md): scripts call Weavie, and Weavie runs
scripts. The connector command (layer 3) has its own design, [connector.md](connector.md), built with this one.
Items marked **Open** are the user's to decide.

## Shape

A session owns a set of armed scripts. Each run is one short shell child holding its own registry credential. The
script calls Weavie through a small `weavie` binary. A block call from a script applies at once, and a wake rides
the delivery workflow turns already use.

```mermaid
flowchart LR
  A["Agent"] -->|"armScript"| M["McpServer"]
  M --> S["ArmedScripts<br/>(HostSession, armed-scripts.json)"]
  S --> R["ScriptRunner<br/>one tick loop per script"]
  R -->|"mints a grant, starts a child"| P["/bin/sh -c text"]
  P -->|"weavie call / weavie run"| C["weavie CLI"]
  C -->|"HTTP tools/call, per-run token"| M
  M -->|"block op"| B["AcpConversation.ApplyDirect"]
  M -->|"wake"| W["pendingWakes"]
  W --> I["IdleTurnDelivery"] --> A
  S -->|"scripts/list"| U["Roster rows and script tab"]
```

It mirrors `WorkflowRunner` with `WorkflowRunStore` and `IWorkflowRunPort` (`HostSession.Workflow.cs:35-44`).
Scripts publish on their own `scripts` feature, so they never set the `_backgroundRunning` flag that forces the
session to Waiting (`SessionStatusMachine.cs:142`) and holds the update drain (`HostCore.Drain.cs:160`).

## Components

| Project | File | Responsibility |
|---|---|---|
| Scripts | `ArmedScript.cs`, `ArmedScriptsDocument.cs` | Records `ArmedScript`, `ScriptRun`, `ScriptCall`, `ScriptState`, `ScriptWake`; the saved document and its source-generated JSON; port `IArmedScriptStore` |
| Scripts | `ArmedScripts.cs`, `ArmedScripts.Changes.cs` | The set: `Arm`, `Stop`, `EndAll(reason)`, `EndArmedFrom(turn)`, `Snapshot`, `Changed`; saved changes and wake delivery |
| Scripts | `ScriptRunner.cs` | One script's tick loop and run outcome |
| Scripts | `IScriptProcess.cs`, `ScriptOutputTail.cs` | Process seam; bounded tail of merged output with a dropped-byte count |
| Scripts | `IScriptCredentials.cs` | Port minting each run's credential, and `IRegistryCallLog`, the run's call log |
| Scripts | `IScriptHost.cs`, `ScriptEnvironment.cs` | Port to the session: `CurrentTurnId()`, `QueueWake(ScriptWake)`, `Notify(text)`; what the set runs with |
| Core | `Scripts/ArmedScriptStore.cs` | Atomic load and save of `WeaviePaths.WorkspaceArmedScriptsFile(id)` |
| Core | `Scripts/ShellScriptProcess.cs`, `Scripts/RegistryScriptCredentials.cs` | The real process, through `ProcessCapture`; a script grant per run |
| Core | `Processes/ProcessCapture.cs` | A `RunAsync(request, IProcessOutputSink, ct)` overload; the existing one uses a buffering sink |
| Core | `Processes/SetupShell.cs` | The shell choice now in `ShellWorktreeProvisioner.cs:52-56`, used by both |
| Core | `Mcp/McpServer.Grants.cs`, `Mcp/McpServer.ScriptTools.cs` | `CreateScriptGrant(ScriptCaller)`; tools `armScript`, `listScripts`, `wake` |
| Core | `Agents/AgentBlockChannel.cs` | `Find`, `Dashboard`, `StagedTitle`, `Submit`; `AgentBlockClaims` (token) and `DirectAgentBlocks` (apply now) |
| Core | `Agents/AgentTurnOrigin.cs`, `AgentTurnSubmission.cs` | `Sender` becomes `Origin` |
| Core | `Agents/IStructuredAgentBlocks.cs`, `IAgentSession.cs` | `Find`, `Dashboard`, `bool Apply(AgentBlockOperation)`; event `HistoryCut(long? keepsBeforeTurn)` |
| ACP | `AcpConversation.Blocks.cs`, `AcpAgentSession.Blocks.cs` | `ApplyDirect(operation)`, routed to the current primary |
| ACP | `AcpAgentSession.Rewind.cs` and the clear path | Raise `HistoryCut` |
| Hosting | `HostSession.Scripts.cs` | Builds `ArmedScripts`, implements `IScriptHost`, owns wake delivery, publishes `scripts` |
| Hosting | `HostCore.Scripts.cs` | Stop handler, detail request, unload refusal |
| CLI | `src/Weavie.ScriptCli/` | The `weavie` binary |
| Web | `agent/agent-scripts-store.ts`, `AgentScriptTab.tsx`, `AgentRosterRows.tsx`, `background-guard.ts`, `commands/registry.ts` | Store, tab, merged rows, pause confirm, commands |

`Weavie.Scripts` is a standalone project that references nothing else in the repo; Core references it.
`ArmedScripts` takes one `ScriptEnvironment` record (store, credentials, `IScriptProcess`, `TimeProvider`, worktree
root, kept-run count) and an `IScriptHost`. Tests build it through one factory.

## The CLI

- **Its own binary, sharing source with the proxy.** `Weavie.ScriptCli`, assembly name `weavie`. The POST and
  event-stream reading in `McpStdioProxy.cs:53-92` moves to one `RegistryHttp.cs` that both projects compile.
- **Not a proxy mode.** The proxy sits in `AppContext.BaseDirectory` (`McpProxyBinary.cs:6`). Putting that folder on
  a script's PATH exposes every host binary.
- **Location.** Published as the proxy is (`HookRelay.targets:83-104`), into `<BaseDirectory>/script-bin/`. The
  runner prepends only that folder to the child's PATH and resolves it at each run start, so an update leaves no
  stale path.
- **Environment.** `WEAVIE_MCP_URL` and `WEAVIE_MCP_TOKEN`, a per-run credential.
- **Protocol.** One POST of `tools/call`. The HTTP handler issues a session id when none is presented
  (`McpServer.Http.cs:26-29`), so there is no handshake. The HTTP wait is unbounded; the run's time limit ends it.
- **Commands.** `weavie call <tool> [<json> | -]`, where `-` reads arguments from stdin and the default is `{}`.
  `weavie run <command-id> [<json>]` sends `runCommand` (`McpServer.cs:588-601`).
- **Stdout.** The result's text content, unmodified, so a tool that returns JSON prints JSON.

| Exit | Meaning |
|---|---|
| 0 | The tool succeeded |
| 1 | The tool returned an error; its text is on stderr |
| 2 | Usage error or invalid JSON arguments |
| 3 | Registry unreachable or the credential was refused (the run is over) |
| 4 | JSON-RPC error |

## Script credential and blocks

- **Mint and revoke.** `ScriptRunner` mints the run's credential through `IScriptCredentials` before starting the
  child and disposes it when the run ends; Core's `RegistryScriptCredentials` calls
  `CreateScriptGrant(new ScriptCaller(run, blocks))`. Admission is atomic with revocation; disposal cancels calls still in flight and
  returns once each has finished, so a call either lands in the run's log or was never admitted. Stop cancels the
  run: kill the process group, then dispose.
- **HTTP only.** A script credential is refused a WebSocket (403), which would also receive the editor's
  notifications.
- **Who called.** The grant gains a call log (a no-op for conversations). `HandleToolCallAsync` (`McpServer.cs:356`)
  records tool, command id, outcome and duration against the run. Arguments are not stored.
- **Direct blocks.** `StageBlock` ends in `call.Blocks.Stage(operation)` (`McpServer.BlockTools.cs:145`); it becomes
  `call.Blocks.Submit(operation)`. A conversation's channel stages a claim token as today. A script's channel calls
  `IStructuredAgentBlocks.Apply`. Findings and walkthroughs share the path.
- **Rows.** `AcpConversation.ApplyDirect` builds the rows `ClaimBlock` builds (`AcpConversation.Blocks.cs:29-47`,
  one shared helper) with no tool row: item id `script-block:<blockId>`, turn id `TurnId()`
  (`AcpConversation.cs:241`). An update carries no rows.
- **Safety.** A script's channel refuses a call that starts after its credential's revocation began, and the
  revocation waits for the calls already admitted, so no block lands once it returns. `ApplyDirect` refuses unless the
  conversation is ready and no rewind is staged; `CommitBlock` takes the transition gate and rechecks `Publishing`
  and the block rules (`AcpConversationPort.cs:27-33`).

| Situation | A script's block call |
|---|---|
| Mid-turn | Applies; the row lands at the current place in the history, so Rewind's positional cut holds |
| Restarting, not yet ready, replaced, or a rewind is staged | Refused: "The conversation is restarting; nothing changed" |
| The run is over | Refused: "The script's run is over; nothing changed" |
| The block was removed | Refused by the block rules |
| Terminal Claude | Refused as today: blocks are shown only in the agent pane (`AgentBlockClaims.cs:86`) |

## Runner

- **Owner.** `HostSession.Scripts`, built beside `Workflow`. Each loop runs in `Background.Run`
  (`SessionTaskScope.cs:20`), so disposing the session cancels it and kills the child.
- **Schedule.** Ticks are measured from the start of a run: first run at arm, then every interval. Measuring from
  the end could never overlap, which would make the overlap rule meaningless.
- **Overlap.** A tick during a live run is skipped. The first skip in a run queues one wake.
- **Process group.** Each run leads a process group of its own: a Unix process group set at spawn (`posix_spawn`
  with `SETPGROUP` on Linux; the native spawn on macOS starts a session) or a Windows job. The run ends when the
  shell exits, and the group is killed then, so nothing it started outlives the run; Stop, the time limit, `/clear`,
  unload and delete kill the group too. The run reads its pipes to their end, bounded by its cancellation, so a
  process that started a session of its own, and left the group, holds the run only until it is stopped.
- **Time limit.** Passing it kills the process group; the script ends Failed with "passed its N s limit".
- **Limits.** An interval or time limit is at most 4,294,967 s (about 49 days), the longest a timer takes; more is
  refused at arm with that limit.
- **Failures.** A run that fails for a reason of Weavie's own ends Failed with "Weavie could not run it: …" and a
  wake, as any failure does; a loop never faults, and ending scripts ends every runner together.
- **Output.** Each run keeps the last 64 KiB of merged output and counts what it dropped. The tab row and any
  failure wake say so: "Last 64 KB of 3.1 MB".
- **Kept runs.** Setting `scripts.keptRuns`, default 10. The tab header says "Keeps the last N runs". The same
  number bounds ended scripts: every live script and the most recent `scripts.keptRuns` ended ones are kept.
- **Shell.** `/bin/sh -c <text>` on Unix. `cmd /c` takes one line, so on Windows the text is written to
  `scripts/<id>.cmd` under the workspace folder before each run, in UTF-8 after `@chcp 65001 >nul` (cmd reads a
  batch file in the console code page) and `@cd /d "%WEAVIE_SCRIPT_WORKTREE%"`. The worktree comes from the
  environment, so no path is written in a code page, and cmd runs from that folder given only the file's bare name,
  so it never parses the user's path as command text. The stored text stays the source of truth.
- **Script size.** At most 64 KiB, refused in the `armScript` result.
- **Folder and environment.** The session's worktree; the host's environment plus the two variables and the PATH
  entry. Stdin is closed.
- **Saved state.** `armed-scripts.json`: each script's id, name, description, text, interval, time limit, arming
  turn, state, failure, next run time and kept runs (times, exit code, outcome, dropped bytes, calls, wakes), plus
  `pendingWakes`. Written on arm, stop, run end and wake; a failure and its wake are one write. Each ended run's output
  is written once to its own file in `armed-scripts.runs/` and deleted when the run is no longer kept, so a save never
  rewrites output.
- **Replacing.** Arming a name stops the old script and drops every pending wake of that name. The arm does not wait for the old run:
  the new script's first run waits for the last runner of that name to end, so two runs of one name never overlap,
  a caller that stops waiting changes nothing, and a script can re-arm itself.
- **Re-arm.** On load an Armed script runs at its saved next time, or at once if that has passed (one catch-up
  run). A run with no end time is marked "interrupted by restart" and is not a failure.
- **States.** Armed, Running, Failed, Stopped, Done (a `once` script that exited 0). Arming a name already live
  replaces it.

## Wake

- **Origin.** `AgentTurnSubmission.Sender` (`AgentTurnSubmission.cs:74`) becomes `AgentTurnOrigin Origin`: `User`,
  `Session(Id, Title)`, `Script(Names)`. It touches the prompt builder, the pane message, the transcript reader,
  the pane and queue protocols, session peers, the embedded guidance, and `protocol-types.ts`.
- **Pane.** The row is headed **Script: name**. The prompt carries a guidance block as session messages do: this
  came from your armed script, not from the user.
- **Delivery.** `IdleTurnDelivery` over Idle and Waiting (`HostSession.Workflow.cs:31`). `ArmedScripts.Deliver`
  reads the saved `pendingWakes`, submits them as one turn with a section per script, and removes them only once the
  agent has accepted the turn. A send that fails (a terminal whose child is not running or did not take every byte)
  leaves them saved, and is tried again at the next status change, or at once when the status changed while it ran.
  Deliveries and every change that drops wakes take turns on one semaphore, so a Stop, `/clear`, Rewind or re-arm
  returns only after a delivery in progress has sent, and none of the wakes it dropped is ever sent. A drop waits for
  it asynchronously, since a Rewind drops wakes under the agent's lock that the send needs.
- **Ownership.** A wake carries its script's id and arming turn. It is saved only while that script is live, and
  ending a script (Stop, `/clear`, replacement) drops its pending wakes; a Rewind drops every wake whose arming turn
  it cuts, so a row pruned since leaves none behind. An arm reads its turn before it commits; one whose turn a Rewind
  cut in between is refused: "The conversation was rewound; nothing was armed."
  `IdleTurnDelivery` keeps only the newest item (`IdleTurnDelivery.cs:24`), so its item carries no data.
- **Weavie's own wakes.** Failure and overlap use the same queue: "Script 'x' failed: exit 2 after 3 s; it is
  stopped", then the output tail.

| Session state | Wake |
|---|---|
| Working, needs input, starting, error | Held |
| Input frozen for a restart | Left saved; sent after the restart |
| Unloaded | Saved; queued on load |
| Terminal Claude | Typed as `[Weavie script "name"] …` (`HostSession.cs:621`) |

## Lifecycle

| Event | Hook | Effect |
|---|---|---|
| Page reload | none | Untouched |
| Agent restart, session reload | none | Survives; block calls are refused while restarting |
| Worker restart, auto-update | `DrainHolds` reads status only (`HostCore.Drain.cs:148-165`) | No hold; re-armed from disk |
| Unload | `UnloadSessionAsync` refuses with the script list unless `pauseScripts: true`; the page asks "Pause scripts?". Passing the check closes the scripts to new arms until the unload ends | Timers stop; the file stays Armed |
| `/clear` | `HistoryCut(null)`; terminal Claude's `SessionStart` with source `clear` (`ClaudeTerminalLifecycle.cs:101`) | `EndAll`, with a pane notice naming the scripts |
| Rewind | `HistoryCut(plan.Turn)` from `CommitRewind` (`AcpAgentSession.Rewind.cs:54`) | `EndArmedFrom(turn)`, the test `plan.Keeps` uses |
| Delete | the delete path (`HostCore.Sessions.cs:880`) | The saved file is deleted |

Recreate, Restart Agent and Reload do not refuse for scripts.

## Roster and tab

- **Wire.** Session feature `scripts`, message `list`: id, name, description, interval, time limit, state, last and
  next run, failure, revision. `AgentBackgroundItem` is untouched.
- **Rows.** `AgentRosterRows.tsx` lists script rows after tasks: name, "every 2m" or "once", a Stop icon.
  `agentSubagentsAvailable` is also true when a script is listed.
- **Tab.** Path `script:<id>`, drawn by `AgentScriptTab.tsx` beside `AgentTaskTab.tsx`: description, script text,
  last and next run, and per run its outcome, output, calls and wakes. It asks for `scripts/detail` again when the
  revision changes.

| Command | Home | Arguments | Shown when | Notes |
|---|---|---|---|---|
| `weavie.script.stop` | Core | `{id}`, required | a script is armed | Action failed severity |
| `weavie.script.show` | Web, *Show Scripts* | none | a script is armed | A picker that opens the tab |
| `weavie.script.open` | Web | `{id}` | not in the palette | Run by roster rows |

None has a default keybinding.

## Registry tools

| Tool | Arguments | Facts its description states |
|---|---|---|
| `armScript` | `name`, `description`, `script`, `interval` (seconds, or `"once"`), `timeLimitSeconds`; all required | Runs with no model; calling Weavie tools from it is free; how to use `weavie call` and `weavie run`; a non-zero exit or the limit stops it and wakes you; arming a live name replaces it; the user sees the name on a row and opens it to read the description, the script and each run's output |
| `listScripts` | none | State and last run output per script |
| `wake` | `text` | Script callers only; one full turn on the session's model, cheap within an hour of the last turn and far dearer after |

## Tests

| Where | Proves |
|---|---|
| `Weavie.Scripts.Tests`, fake process, store and time | Ticks from run start; one overlap wake per run; time limit; exit code to Failed; dropped-byte count; kept runs; store round-trip; one catch-up run; `EndArmedFrom` |
| Core `McpServer` and script tools | A script credential resolves; a script re-arms itself through the registry; a revoked one is refused; the call log; `wake` refused for a conversation; direct against token submit |
| ACP | `ApplyDirect` between turns and mid-turn; refused when detached or a rewind is staged; Rewind keeps or drops the row |
| Hosting | Wakes coalesce; held while Working; survive dispose and reload; status stays Idle with a script armed; unload refusal; `HistoryCut` wiring |
| CLI | Exit codes and stdout against a loopback `McpServer` |
| e2e `script-live-block.spec.ts` | FakeAcp arms a script that runs `weavie call updateBlock`; the block changes with no turn; row, tab, Stop |
| e2e `script-wake.spec.ts` | A failing script produces one headed wake turn; the row shows the error |

Script runs appear in `ProcessCapture.Activities`, so the operation budget tests count them.

## Build steps

1. `AgentTurnOrigin` across host and web.
2. `ProcessCapture` sink overload and `SetupShell`.
3. `AgentBlockChannel`, `IStructuredAgentBlocks`, `ApplyDirect`.
4. Script grant, call log, `wake`.
5. `Weavie.ScriptCli` and its build targets.
6. `Weavie.Scripts`, its Core adapters, `armScript`, `listScripts`.
7. `HostSession.Scripts`, wake delivery, `HistoryCut`, unload refusal, the stop command.
8. Web store, rows, tab, commands, confirm.
9. The two e2e specs.
10. Docs: the deferral in [workflows.md](../workflows.md), [background-work.md](../background-work.md),
    [conversation-layer.md](../conversation-layer.md), [commands.md](../commands.md), and
    `docs/concepts/armed-scripts.md` with its line in `AGENTS.md`.

## Room for the connector command

- The CLI is tool-agnostic and its wait is unbounded, so `weavie call connector …` needs no CLI change.
- `ScriptCall` gains usage (tokens, cost) when the command lands; the tab already lists calls per run.
- Disposing the grant cancels calls in flight, which is what stops a helper turn on Stop or the time limit.
- The warm helper is long-lived, so it goes under `ProcessSupervisor`, owned by the session or host, never by
  `ScriptRunner`.

## Decided

| Topic | Decision |
|---|---|
| Terminal Claude | Not a target. `weavie.script.show` is its only surface |
| Tools a script may call | All of them, stage tools included; no special cases |
| Ended rows | The most recent `scripts.keptRuns` stay, until `/clear` or the name is armed again; no Remove |
| Old saved pane rows holding `sender` | Dropped; they lose their heading |
| Scripts arming scripts, a wake on every tick | Allowed; coalescing is the only limit |

## Security

A script adds no new way in. It connects to the registry's loopback listener (`McpServer.cs:140`) and passes the
same token check as an agent's tool calls (`ResolveGrant`, `McpServer.Http.cs:14`), with a token minted for one
run. It can do what the agent can and no more.

One exposure is new: the token is in the script's environment, so every program the script starts can use it
until the run ends. Each call is listed against the run in the script's tab.

## Not verified

- That the agent's own approval of Weavie's tools gates `armScript`; the launch settings may auto-allow them.
- A Rewind in terminal Claude cannot be observed, so scripts survive it there.
- `WriteBlock` with no rows, beyond reading it (`ConversationOutput.cs:42-49`), and how the page draws a block
  row that arrives after a turn's last reply.
- Windows: the `.cmd` file and the run's job object are designed, not tested.
- That the host's environment has `gh` and the user's PATH, as a login shell would.
- A child can outlive a hard kill of the worker; its credential dies, its side effects do not.
- Arming from a side chat or a stage conversation: the arming turn is the primary's.
- Whether deleting a session removes its workspace folder; whether the test projects have a fake `TimeProvider`.
