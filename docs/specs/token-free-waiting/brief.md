# Token-free waiting

Status: research brief, nothing built. Decisions marked **Open** belong to the user.

## Problem

An agent waiting on something outside its conversation polls for it, and every poll is a model turn.

- **Watching a pull request.** A stage that stays with a PR until merge polls GitHub for checks, comments and
  conflicts. [workflows.md](../workflows.md) leaves this to the agent and defers Weavie-owned triggers, so the
  workflows about to ship stop watching at green checks.
- **Live blocks.** A chart or table shown with `showBlock` refreshes only through an `updateBlock` turn
  ([design](../acp-rich-content/design.md), "A turn with nothing to say").

## Recommendation

Build a **watch**: a session-owned, persisted subscription that Weavie runs without the model and that wakes the
agent with one turn when something changed. Ship the **built-in pull request watcher first**. Build script
watches and model-free block updates later, on the same owner, store and delivery, when a concrete need that is
not a pull request appears.

| | Built-in PR watcher | Agent-written script watch |
|---|---|---|
| Runs | an extension of the existing per-session PR poll | a one-shot command per tick |
| Works for | every provider, terminal Claude included | every provider |
| Agent can get wrong | nothing | the script, the signal, the interval |
| New trust question | none | an unattended command outside the permission gate |
| Overlaps | nothing an agent has | Claude's Monitor and background Bash |
| Covers | checks, comments, conflict, merged, closed | anything |
| Feeds a live block | only PR data the overview already shows | yes |

## What exists today

| Mechanism | Model turn | Survives worker restart | Holds auto-update | Providers |
|---|---|---|---|---|
| `ScheduleWakeup` | every wake | no | yes, as Weavie's `wake-up` task | Claude |
| Cron | every fire | yes, fires again after `session/load` | one-shot yes, recurring no (terminal) | Claude |
| Monitor, background Bash | only when the script prints | no | yes, announced task | Claude |
| `PullRequestStatusMonitor` | never | rebuilt with the session | no | all |

Sources: [runner-auto-update.md](../runner-auto-update.md) (the update gate), [background-work.md](../background-work.md),
`AcpBackgroundWork.Tasks.cs:50`, `HostCore.Drain.cs:160`.

- Every loaded session already polls its branch's pull request with no model: 30 seconds while Working or
  Waiting, 5 minutes while quiet with an open PR (`HostCore.PullRequestStatus.cs:9`). The snapshot holds number,
  URL and state and goes only to the page.
- A quiet poll that finds the same snapshot publishes nothing (`PullRequestStatusMonitor.cs:87`), and checks and
  comments are re-read only for a visible page ([pr-comments.md](../pr-comments.md)). So today's poll cannot
  notice CI finishing or a new comment in a background session.
- A block operation is applied only when its claim token returns on the agent's own tool row. The write itself,
  `AcpConversationPort.CommitBlock`, takes an operation and a list of rows and needs no token.
- Weavie already sends turns it authors: a workflow's owed turn goes through `IdleTurnDelivery`
  (`HostSession.Workflow.cs:29`), survives a restart, and reaches terminal Claude. `messageSession` does not
  reach terminal Claude and its queue is in memory.

## Design

```mermaid
flowchart LR
  Agent -->|"watch tool"| Set["WatchSet<br/>(HostSession, saved per workspace)"]
  Stage["workflow stage on:"] --> Set
  Set -->|demand| Mon["PullRequestStatusMonitor"]
  Mon -->|"status + detail"| Diff["PullRequestEvents.Diff(cursor)"]
  Diff -->|"events + new cursor, one save"| Set
  Set -->|"owed turn"| Idle["IdleTurnDelivery"]
  Idle -->|"From watch: PR #12"| Agent
  Set --> Roster["roster row with Stop"]
  Set -.->|"pr.merged"| Run["WorkflowRunner.CompleteStage"]
```

### Ownership

- `Weavie.Core/Watches`: `Watch` (id, source, note, cursor, pending events, creating turn), `WatchSet`,
  `IWatchStore`. `HostSession` owns the set; the file sits beside the workflow run file
  (`WeaviePaths.WorkspaceWorkflowRunFile`).
- A watch is not `AcpBackgroundWork`. Background work forces the session to Waiting
  (`SessionStatusMachine.cs:142`), which holds the update drain, and every restart, `/clear`, Rewind and unload
  ends it. A watch is saved and re-armed, so the session stays Idle and an update proceeds.
- The roster shows it as a new `AgentBackgroundKind.Watch` row with Stop, through the existing
  `weavie.agent.stopBackgroundTask`. Registry tools: `watch` and `listWatches`.

### Lifecycle

| Event | Watch |
|---|---|
| Page reload | untouched |
| Session reload, agent restart | survives; an owed turn is queued again from the store |
| Worker restart, auto-update | survives; the first poll diffs against the saved cursor; no update hold |
| Unload | pauses after a confirm; catches up from its cursor on load |
| `/clear` | ends with a notice naming it (**Open**) |
| Rewind | ends when rewound past the turn that created it |
| Session delete | removed |
| PR merged or closed | fires once, then ends |

An unloaded session's watch does not poll: the monitor belongs to a loaded session, and loading one starts an
agent process the user did not ask for (**Open**).

### Wake-up

- Events queue in the store. The owed turn is "everything pending", composed when it is sent, so several events
  between two idle moments become one turn. Pending events clear when the turn is claimed.
- A working, starting or input-waiting session is never interrupted; the turn waits for Idle.
- `AgentTurnSubmission.Sender` becomes a closed origin (session or watch), so the pane heads the row
  **From watch: PR #12** and the agent receives the events as labelled data, not instructions.

### Pull request watcher

- The monitor gains a watched demand: while a watch is armed it polls at the active interval and re-reads the
  PR detail each time. There is one poller.
- The detail query (`GitHubReviewProvider.Discussion.cs:19`) adds the head commit id, `mergeable` and
  `mergeStateStatus`, and the viewer login.
- `PullRequestEvents.Diff(cursor, status, detail)` is a pure function. The cursor holds the head sha, settled
  checks per sha, seen conversation ids, state and mergeable. Events are edges, each fired once: checks settled
  for a sha, new comments or reviews by someone else, conflict appeared, merged, closed. Cursor and pending
  events are saved together, so a crash neither repeats nor loses an event.
- A host other than GitHub is refused with the monitor's existing message.

### Workflows

A stage gains `on:`. The engine stays forge-blind: `IWorkflowRunPort` gains `Watch` beside `Kickoff`.

```yaml
- id: watch
  on: [pr.comment, pr.checksFailed, pr.conflict]
  run:
    prompt: Address what changed on the PR. Draft replies into my pending review; never submit it.
  until: pr.merged
```

- `pr.merged` completes the stage from the host, with no agent turn.
- Each other event kicks off the stage's prompt with the event attached.
- `watching` becomes a saved run phase; today it is derived from the session's Waiting status
  (`WorkflowRunSummary.cs:65`), and a watching session is now Idle.
- This reverses the deferral in workflows.md. Its condition, run history showing unreliable waiting, cannot be
  met because run history is not built; the reasons here are cost and providers with no wake-up.

### Script watches (later)

- The agent passes the command text, an interval and a timeout, all required. Each tick is one
  `ProcessCapture` run in the session's worktree; nothing is long-lived, so `ProcessSupervisor` does not apply.
  `ProcessCapture` needs a variant with a deadline and an output limit.
- Empty output is quiet. Output that differs from the last fired output is an event.
- A timeout, a non-zero exit or output over the limit ends the watch as Failed in the roster and sends one
  wake-up saying so. Nothing is truncated or retried.
- Creating one asks the user once, showing the exact command. Weavie stores the command text, never a path.
- A repository workflow cannot arm one until the repository trust flag exists.

### Model-free block updates (later)

- A watch holds `{conversation, block id}` and calls `CommitBlock` with no rows through a new method on the
  root conversation. The block store, the live push and restart recovery are unchanged.
- `/clear` or a Rewind that removes the block ends the binding with a notice.
- It needs a data source. The PR watcher alone can only feed a checks table the PR overview already shows, so
  this follows script watches.

## Security and trust

| Risk | PR watcher | Script watch |
|---|---|---|
| Runs outside the per-call permission gate | no command runs | one approval of the exact command |
| Changes after approval | n/a | command text stored, not a path |
| Outlives the conversation | polls GitHub only | roster row and Stop |
| Outside text becomes a turn | same as the agent reading comments; sent as labelled data | same, plus script output |
| Credentials | Weavie's forge credential | the worker's environment, as the agent's shell has |
| Runaway wake-ups | edges fire once | fires on changed output; failure ends it |

## What the user sees

- A roster row: **Watching PR #12 · checks, comments, conflict**, with Stop.
- Its task tab: last poll, polls made, wake-ups sent, last event. These are counts; tokens saved would be a guess.
- A workflow run line: `watch · watching PR #12`.
- Each wake-up row is headed with its cause.

## Build order

1. Submission origin, `WatchSet`, store, roster kind and Stop, proven with a fake source.
2. `PullRequestEvents.Diff`, the monitor's watched demand, the query additions, the `watch` tool.
3. Workflow `on:` and `until:`, the saved `watching` phase, and the workflows.md update.
4. Script watches, then block updates, when a need outside pull requests appears.

Left out: webhooks, watchers for anything but pull requests, polling for unloaded sessions, forges other than
GitHub.

## Open decisions

1. Reverse the workflows.md deferral now, without run history?
2. Does an armed watch let auto-update proceed? Recommended: yes.
3. `/clear`: end the watch, or keep it? Recommended: end it with a notice.
4. Unloaded sessions: stay paused, or load the session when its PR changes? Recommended: stay paused.
5. Wake on a passing check run, or only on failure, comment, conflict, merged and closed?
6. Script watches: build after the PR watcher, or not at all while Claude has Monitor?
7. Live blocks: accept that they wait for script watches?

## Not verified

- The token cost of one polling turn; it depends on context size and cache state.
- GitHub rate-limit headroom for a detail query every 30 seconds per watched session; GraphQL has no `304`.
- That `SendAgentInput` reaches a running terminal Claude; only the workflow call site was read.
- Where watch rows join the published roster, and what `Publishing` is during a history load or Rewind.
- Whether the viewer login is already fetched.
- That Codex has no wake-up of its own; this comes from an earlier real-wire probe, not from today's reading.
- That a quiet Claude Monitor costs no tokens.
