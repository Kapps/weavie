# Token-free waiting: scripts that drive Weavie

Status: research brief, nothing built. Items marked **Open** are the user's to decide.

## Problem

An agent that waits on something outside its conversation polls for it, and every poll is a model turn.

- **Watching a pull request.** A stage that stays with a PR until merge polls GitHub for checks, comments and
  conflicts. [workflows.md](../workflows.md) leaves this to the agent, so the workflows about to ship stop watching
  at green checks.
- **Live blocks.** A chart or table shown with `showBlock` refreshes only through an `updateBlock` turn
  ([design](../acp-rich-content/design.md), "A turn with nothing to say").

## The feature

A script can drive Weavie without the model. The agent writes a script; Weavie runs it once or on an interval; the
script calls Weavie's tools and commands directly. Watching a PR and refreshing a chart are two uses of it.

```mermaid
flowchart LR
  A["Agent"] -->|"arms a script"| R["Script runner<br/>(session-owned, saved)"]
  R -->|"once, or every N seconds"| S["Script"]
  S -->|"gh, curl, any CLI"| X["Outside data"]
  S -->|"weavie call / weavie run"| W["Weavie tools and commands"]
  W --> B["Update a block: no turn"]
  W --> K["Wake the agent: one turn"]
  W --> C["Call a connector: one small-model turn"]
  R --> T["Roster row and tab, with Stop"]
```

| Layer | Adds | Order |
|---|---|---|
| 1. Scripts call Weavie | a command-line client with its own credential; block calls that apply with no turn; a wake tool | first |
| 2. Weavie runs scripts | once or on an interval; saved with the session; roster row, tab, Stop; survives restart | first |
| 3. Connector command | a script calls a connector tool through a warm small-model helper | next |
| 4. Other triggers | a workflow stage that is a script | later |
| 5. Library | saved, reusable scripts | later |

## Decisions made

| Topic | Decision |
|---|---|
| How a script acts | It calls any Weavie tool or command. No tool is off limits for now |
| How a script reaches Weavie | A small command-line tool. stdin/stdout was rejected: replies are awkward in shell, and the script's own output and child programs share the stream |
| Wake-up | Free text from the script |
| State between runs | The script's own business |
| Schedule | Run once, or on an interval. No long-running streams |
| Approval to arm | Follows the session's permission mode |
| Failure | A non-zero exit, or passing the time limit the agent gave. The script stops, its row shows the error, the agent is woken with the output |
| A run still going at the next tick | That tick is skipped and the agent is woken |
| Blocks | A script may create and update blocks and dashboards |
| What the user sees | A roster row that opens a tab like a background task: the script, its runs, their output. The tab keeps the last several runs and says so |
| PR watching | A script using `gh`, to start. `gh`'s own watch commands poll; there is no push |
| Connectors | One Weavie command, fork per call, all hidden from the agent |
| Library | After the first layers. Saving to it needs approval |
| Overlap | The agent is woken once, not on every skipped tick |
| What ends a script | Pauses on unload; ends on `/clear` and on a Rewind past the turn that armed it |
| Script language | Whatever the agent picks, run through the shell Weavie uses for setup commands |
| Connector helper | The agent and model already set for ad-hoc inference (`inference.defaultProvider`, `inference.model`, `inference.effort`). Its connectors are that agent's. An empty `inference.model` means the agent's default model, which may not be cheap. The terminal `claude` provider cannot fork, so the command fails and says so |

## What exists today

| Mechanism | Model turn | Survives worker restart | Holds auto-update | Providers |
|---|---|---|---|---|
| `ScheduleWakeup` | every wake | no | yes | Claude |
| Cron | every fire | yes | one-shot yes, recurring no (terminal) | Claude |
| Monitor, background Bash | only when the script prints | no | yes | Claude |
| `PullRequestStatusMonitor` | never | rebuilt with the session | no | all |

Sources: [runner-auto-update.md](../runner-auto-update.md), [background-work.md](../background-work.md),
`AcpBackgroundWork.Tasks.cs:50`, `HostCore.Drain.cs:160`.

Claude's Monitor is the closest thing: a script that wakes the agent when it prints. It is Claude-only, stops on
restart, holds the update, and cannot update a block.

## Layer 1: scripts call Weavie

- **Client.** A small binary that reads the registry address and a credential from its environment:
  `weavie call <tool> <json>` and `weavie run <command>`. `Weavie.McpProxy` already does the connection and
  session handshake, so this may be a second mode of that binary. The script's stdout stays free for the tab.
- **Credential.** Each script gets its own grant on the session's registry, as each conversation does today
  ([conversation-layer.md](../conversation-layer.md), "Workflow and tool ownership"). Weavie knows which script
  made a call and revokes that grant on Stop. Weavie hands a fresh one to every run.
- **Blocks.** Today a block operation waits for a claim token on the agent's own tool row
  (`McpServer.BlockTools.cs:145`). A script grant's block calls apply directly through
  `AcpConversationPort.CommitBlock`.
- **Blocks between turns.** A row written between turns takes the latest turn's number (`AcpConversation.cs:241`)
  and Rewind cuts by position (`AcpRewindPlan.cs:15`), so it is kept or removed correctly. `/clear` or a Rewind
  past a dashboard deletes it; the script's next call fails.
- **Wake.** A new tool, callable by a script grant, that queues one turn for the agent through
  `IdleTurnDelivery` (`HostSession.Workflow.cs:29`). It waits for Idle, never interrupts, survives a restart, and
  reaches terminal Claude. The pane heads the row with the script's name.

## Layer 2: Weavie runs scripts

- **Owner.** `HostSession` owns the set of armed scripts, saved beside the workflow run file
  (`WeaviePaths.WorkspaceWorkflowRunFile`). Weavie stores the script's text, never a path.
- **Not background work.** Background work forces the session to Waiting (`SessionStatusMachine.cs:142`), which
  holds the update drain, and every restart ends it. An armed script is saved and re-armed, so the session stays
  Idle and an update proceeds.
- **Each run** is one short child process through `ProcessCapture`, which needs a variant with a time limit and
  bounded output. Nothing is long-lived, so `ProcessSupervisor` does not apply.
- **Arming** takes the script text, a name, a description, an interval or "once", and a time limit, all required.

| Event | Armed script |
|---|---|
| Page reload | untouched |
| Agent restart, session reload | survives |
| Worker restart, auto-update | survives, re-armed from disk; does not hold the update |
| Unload | pauses after a confirm; resumes on load |
| `/clear` | ends with a notice |
| Rewind past the turn that armed it | ends |
| Session delete | removed |

## Layer 3: the connector command

Weavie cannot use the agent's connectors itself: the agent process holds the connection and the sign-in, and ACP
has no request that asks an agent to run a tool. A claude.ai connector is a link from the agent process to
`https://mcp-proxy.anthropic.com`, opened when the process starts.

So a script calls one Weavie command with a connector tool's name and arguments. Weavie runs it through a helper
agent on a small model and returns the tool's own result with the real token counts and cost.

```mermaid
sequenceDiagram
    participant S as Script
    participant W as Weavie
    participant H as Helper (fork of a warm base)
    participant C as Connector
    S->>W: call connector tool + arguments
    W->>H: fork, set model
    W->>H: status? (no model)
    H->>W: connected
    W->>H: one prompt
    H->>C: tool call
    C->>H: result
    H->>W: result on the stream, usage
    W->>S: result, tokens, cost
```

Measured against claude-agent-acp 0.109.0 on Haiku 5.5, effort low, in an empty folder:

| Tick | Read from cache | Written to cache | Cost (USD) | Connector call |
|---|---|---|---|---|
| Fresh session, sent at once | 14,161 | 8,175 | 0.0019 | n/a |
| Fresh session, after connectors connect | 24,772 | 0 | about 0.0003 | n/a |
| Kept session, connector call | 50,819 | 389 | 0.0006 | worked |
| Fork, connector call, sent at once | 25,178 | 846 | 0.0005 | failed: not connected yet |
| Fork, connector call, after connectors connect | 51,312 | 1,376 | about 0.0008 | worked |

- **Fork per call.** The fork reads the base's cache and never grows. Each fork is a new agent process, and its
  connectors take about half a second to connect. Weavie waits for that with the adapter's status request, which
  uses no model.
- **The same wait fixes cache misses.** A prompt sent before connectors connect has a different setup from one
  sent after, so the two never share a cache entry.
- **Cost.** About $0.0006 per call. A chart refreshed every 2 minutes for 8 hours is about 15 cents.
- **Cache lifetime is one hour.** A call after a longer gap re-sends the setup, under a cent.
- **The folder matters.** Setup was 22k tokens in an empty folder and 42k in this repository. The helper runs
  outside the repository.
- **A fork starts on the default model.** The model is set on every fork.
- **A short replacement system prompt is not worth it.** It saved about 5k of 25k setup tokens; the tool list is
  most of the setup. Measured on claude-agent-acp 0.113.0, where the fork numbers also held.
- **The helper's first call** in a base spends an extra request finding the tool. The base is warmed once.

| Connector state | Command result | Tokens |
|---|---|---|
| Connecting | waits, up to the caller's time limit | none |
| Needs sign-in, failed, or disabled | fails at once with the reason | none |
| Connected, call slow or erroring | fails with the tool's error | one helper turn |

## Cost facts for the agent writing a script

Stated in the tool descriptions as facts, with the real numbers returned by each call.

| Fact | Why it matters |
|---|---|
| Running the script and calling Weavie tools uses no model | the default path is free |
| Waking the agent is one full turn on the session's model; cheap within an hour of its last turn, far dearer after | wake rarely, and put everything needed in the wake text |
| A connector call is one small-model turn | cheap, not free |
| The connector's whole result is paid for on every call | ask for only the fields and range needed |
| Each run's tokens and cost show in the script's tab | check, don't assume |

## Security and trust

The agent already has a shell and the whole registry, so a script gains no new power. What is new:

| Risk | Answer |
|---|---|
| Runs later, with nobody watching | roster row, tab and Stop; arming follows the permission mode |
| Changes after arming | Weavie keeps its own copy of the text |
| Outside text becomes a turn | a wake is headed with the script's name; a stranger's PR comment can arrive this way, as it does when the agent reads comments itself |
| Repository-supplied scripts | wait for the repository trust flag ([workflows.md](../workflows.md), "Deferred") |
| Runaway cost | failure and overlap both stop or report; costs are shown per run |

## Build order

1. The script client, per-script grants, direct block calls, the wake tool.
2. The runner: arm, interval, time limit, failure, saved state, roster row, tab, Stop.
3. The connector command with a warm base and a fork per call.
4. A workflow stage that is a script; then the library.

Left out: a native PR source, webhooks, streaming scripts, Weavie connecting to MCP servers itself.

## Open

1. Finding the cheap model is a wider question than this feature. Agents describe a model with a name and a
   blurb, never a price; the Claude adapter does report each turn's cost, so Weavie could measure it.
2. Codex as the connector helper: a kept session stayed warmer than a fork in one run (112 uncached input tokens
   against 3,457). Fork per call may be Claude's best shape and not Codex's.
3. Reversing the deferral in workflows.md ("Weavie-owned event triggers are deferred"): a script stage is a
   different mechanism, but the same intent.

## Not verified

- Codex (codex-acp 2.12.1) has fork, the same no-model `/mcp` status, and cached-token counts, but reports no
  cost. A connector call through a Codex helper was not tested. Other agents were not looked at.
- The agent's default time limits for connecting and for a tool call, and what a link dropping mid-call looks like.
- How the page draws a block that arrives after a turn's last reply, or in the middle of a running turn.
- A wake to terminal Claude is typed into the terminal (`HostSession.cs:621`), as workflow turns are. It joins
  anything the user has half-typed; not tested.
- The memory cost of an idle helper process.
- A small model copying arguments exactly; it did in every test, over a handful of calls.
- The cost of waking the main agent; the figures used are list prices, not measurements.
