# Background work in the native ACP pane

A native ACP session can run work beside its turns: **subagents** (child conversations the agent spawns) and
**background tasks** (a backgrounded shell command, a Claude workflow). Weavie renders both, lets the user stop
tasks, and refuses actions that would silently end them.

## Protocol

The native pane's `initialize` declares exactly:

```json
"clientCapabilities": { "subagents": {},
  "session": { "configOptions": { "boolean": {} }, "notices": {} },
  "_meta": { "jetbrains": { "air": { "version": 1, "capabilities": ["nativeSubagentSessions", "asyncTasks"] } } } }
```

Inference and consult clients declare none of these. The AIR extension is a documented, opt-in contract both
official adapters implement; declaring it also turns on the AIR base bundle, of which Weavie reads:

- `asyncTasks.backgrounded` on a tool call: the call handed its work to a task, so it never holds the turn
  (`AgentPaneMessage.Background` carries this to the pane);
- `subagent` on a tool call: its subagent's card represents it, so the row is not shown;
- `customAnswer` on an elicitation property: the free-text companion of a choice question, which therefore offers
  Other. A typed single choice is sent as the answer; typed text beside multiple picks goes into the companion.

AIR markers are sticky per tool call. Unknown update kinds still fail the session. claude-agent-acp hides a
subagent's spawning `Agent` tool call from the parent yet sends the parent a metadata-only update for it; an
update for an unannounced call that carries nothing but `_meta` changes nothing and is ignored, while any other
update for an unknown call remains a protocol failure.

## Ownership

```mermaid
flowchart LR
  Root["root AcpConversation<br/>(primary or /btw side)"] --> Work["AcpBackgroundWork"]
  Work --> Sub["subagent AcpConversation<br/>(role Subagent, AdoptedOpening)"]
  Sub -- nested spawn --> Work
  Work --> Tasks["async tasks"]
  Session["AcpAgentSession"] -- aggregates roots --> Items["BackgroundWork / agent/background"]
  Items --> Tray["roster, cards, rail status"]
```

- A `subagent_spawned` update adopts the child session as a read-only `AcpConversation`: its endpoint is opened
  and bound on the parent's process from inside the announcement, so none of the child's traffic precedes it.
  It has the full request machinery, so a subagent's approvals and questions are answered in its card through
  request ids namespaced by its conversation id. It never opens, prompts, steers, sets controls, or closes.
- Nested spawns join the same root's work, naming their parent; `subagent_state_update` ends a subagent (a
  `turn-completed` with its state and `CompletedAtMs`) and retires it once its own nested subagents have ended.
- Tasks are keyed by the agent's task id. Progress only updates the live item; a later terminal state corrects an
  earlier one (Claude reports `stopped`, then `completed`). A terminal state's `summary` (a failure's error) is the
  item's `Summary`; `toolCallId` and `outputFilePath`, which Claude may send only late, make the started tool call the
  item's transcript item and its output file the item's `OutputPath`. Stopping a task sends `_session/async_task/stop` on
  the root conversation's endpoint even when a subagent started it.
- Claude's `ScheduleWakeup` is announced by nothing until the turn it starts, and a restart loses it. Its
  completed tool call makes Weavie's own task (`wake-up`, not stoppable): a later call replaces it, one with
  `stop` ends it, and so does the progress line of the turn it starts ("A scheduled wakeup fired"). A replayed
  call arms nothing.
- A conversation loading history treats announcements as replays: a replayed id gets a retired sink owner whose
  traffic drops, an id already owned keeps its owner, and their later states are ignored. A retired endpoint that
  receives an announcement sinks the child the same way.
- Finished items stay until the root's next prompt; there are no timers.

## Lifecycle

```mermaid
stateDiagram-v2
    [*] --> Running: spawned
    Running --> Paused: agent pauses (task)
    Paused --> Running
    Running --> Completed
    Running --> Failed: agent reports, or the root fails
    Running --> Stopped: user Stop, restart, /clear, Rewind, unload
    Stopped --> Completed: a later terminal state corrects it
    Completed --> [*]: cleared at the next prompt
    Failed --> [*]
    Stopped --> [*]
```

The root's failure ends its subagents and tasks as failed; a restart, `/clear`, or Rewind ends them as stopped.
Running work keeps the session status on Waiting unless it works or needs input, which holds the update drain.
The runtime reports whether work runs in the transition that records it, so a turn ending over running work
settles straight to Waiting; only the item list sent to the pane is coalesced.

A task that ends `completed` or `failed` while its root has no turn open (no prompt, no `turn` task) is answered in a
turn the agent starts itself, which Claude announces only later as a `turn` task. Until then the root owes that turn,
which counts as running, so the session stays on Waiting across the gap. The next `turn` task or prompt takes it; a
restart, `/clear`, Rewind or unload drops it. Only an agent whose initialize result lists `backgroundSubagents` among
its AIR capabilities owes such a turn (claude-agent-acp does, codex-acp does not, and Codex starts no turn on its own),
and a stop or a replayed item owes none. A background subagent never ends outside a turn: Claude holds its prompt open
until the subagent finishes.

## Presentation

- **Turn activity** — the turn's disclosure in the transcript shows its progress, elapsed time while
  working, and the number of subagents it spawned. Opening it reveals those agents and the turn's work.
  Pending questions and permissions appear with their controls even when the turn is collapsed.
  Answering preserves the reader's expansion choice. Each agent row opens its live transcript
  (`weavie.agent.openCard`), keeps its parent label for nested spawns, and remains available in history.
- **Background Work** — a collapsed roster above the composer lists session tasks and
  [armed scripts](../concepts/armed-scripts.md). Its header shows the running count. Running rows
  precede finished rows, and each row opens its own tab. Stop exposes the reason when a task or
  subagent cannot be stopped independently. A turn the agent started without a prompt is listed
  while it runs, and after completion only if it failed (`AgentBackgroundItem.Listed`).
  A script row shows its schedule and opens its tab (`weavie.script.open`). Its Stop is disabled once it ends.
- **Workflow card** — a Claude workflow (`taskType` `workflow`; Claude reports `showInTranscript: false` for
  workflows) journals an item `task:<id>` from spawn to its final state, joined live with the task's usage and
  Stop. Phase 2 (phases, agent rows, log lines) attaches to this item.
- **Task tab** — a task's own read-only editor tab (path = its item id): type, live state and elapsed time, start
  time, usage, detail, last activity, result or error, a link to its output file, and the output of the tool call
  that started it. It follows the task live and says so once the task is cleared.
- **Strip** — a roving-focus toolbar above the composer lists the expanded dashboards and BTWs
  ([card tabs](card-tabs/design.md)); clicking or Enter opens one in its tab, and ✕ collapses it.
- **Commands** — `weavie.agent.toggleTurnWork` (Web, *Expand or Collapse Turn Activity*) opens or
  closes a transcript disclosure. `weavie.agent.toggleBackgroundWork` (Web, *Expand or Collapse
  Background Work*) controls the session's task and script roster. `weavie.agent.stopBackgroundTask` (Core, `{id?}`; no id
  stops the most recently started stoppable task), gated by `agentBackgroundActive`;
  `weavie.agent.focusStrip` (Web, *Focus Agent Strip*), gated by `agentStripActive` (a card is expanded);
  `weavie.agent.openBackgroundItem` (Web, `{id}`, out of the palette; an unlisted id is refused), which the roster's
  task rows run. None has a default keybinding.

## Stopping actions

Unload, delete, Recreate, Restart Agent, `/clear`, and Rewind refuse while background work runs, with
`{"session":{slot,incarnation},"backgroundWork":[{name,type,state,startedAtMs}]}` as the result data, unless called with
`stopBackgroundWork: true` (MCP callers see the same refusal, naming the work in its text). A turn the agent started
without a prompt (Claude's adapter reports it as a task of type `turn`, e.g. answering a finished task) is the session's
own work, like a prompted turn: it shows in the roster but never refuses. The web
turns it into a "Stop background work?" confirm whose list follows that session's work live. Its confirm names the
action ("Stop and restart", "Stop and unload", …) and re-runs with consent; Keep running is the Enter/Esc default. Work
that finishes while it is open, or whose session goes away, re-runs the action without consent, so anything started
since is asked about again.
Exit Weavie asks about every loaded session on this machine.
Armed scripts are not background work and refuse nothing but unload: it refuses with
`{"session":{slot,incarnation},"scripts":[{name,everySeconds}]}` unless called with `pauseScripts: true`, and the web
asks "Pause scripts?" ("Pause and unload"). A paused script stays armed and resumes when the session loads.
A page reload or Reload Agent History does not ask: the work keeps running on the host. With running work,
`/clear` and Rewind restart the process instead of replacing the conversation on it, since only that stops it.
