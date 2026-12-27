# Workflows

Status: partially built — see [Built so far](#built-so-far).

## Built so far

The first slice runs a workflow end to end in one session, for terminal Claude and native ACP agents alike:

- **Definitions** — YAML from all three scopes (parsed with YamlDotNet's low-level parser, AOT-safe), one field table
  that drives both the JSON Schema and positioned diagnostics, `listWorkflows` / `getWorkflowSchema` /
  `validateWorkflow` / `forkWorkflow`, and the `author-workflow` prompt. Built-ins: `basic-task`, `spec-driven`, `watch-pr`. A workflow's `id`
  equals its file name.
- **Fields** — `inputs`, `agents` (`provider`, `model`, `options`), and stages with `if`, `foreach`, `agent` or
  `role`, `context`, `outputs`, exactly one of `run` (`prompt` or `skill`, `args`), `stages`, or `workflow` (`id`, `args`), and `then` (a sibling,
  `done`, or a decision with `ask`, `choices`, `limit`, `by`, `confidence`). Every other field is rejected as an unknown
  key.
- **Nested and repeated stages** — a stage with `stages` runs them in order and finishes with outputs it copies from
  them; `foreach` repeats a stage once per entry of a list, each entry with its own conversations. The run keeps a
  record per level it is inside. See [workflow-nested-stages](workflow-nested-stages/design.md).
- **Continuation** — a top-level stage with `workflow` ends the run and starts that workflow in the same session; see
  [Continuation](#continuation) and [workflow-continuation](workflow-continuation/design.md).
- **Agents and context** — relative to the conversation a stage sits in: `continue` borrows it; `fork` and `fresh` own a separate native ACP conversation,
  which a `fresh` stage keeps for the run and `{ reuse: <stage> }` continues
  ([workflow-context-reuse](workflow-context-reuse/brief.md)).
  A stage's `agent` selects its model and options on the session's provider before prompting; a stage's `role` does
  the same with the agent the user saved for that role and provider. A `fresh` stage whose agent is on another
  provider runs there with no card. Stage results and user questions return to main. See
  [workflow-agent-selection.md](workflow-agent-selection.md), [workflow-roles](workflow-roles/design.md), and
  [conversation-layer.md](conversation-layer.md).
- **Runs** — a session-owned run persisted per worktree; started by `weavie.workflow.run` or `weavie.session.new`
  with `workflow`, a `prompt`, and `inputs`; the stage block on every turn; `completeStage` (outputs + summary) / `failStage`;
  Answer, Resume, Jump to Stage, and Cancel as commands taking the run id. The user answers a question by telling the
  agent, which runs `weavie.workflow.answer` with the question's number.
- **Decisions** — answered by the decision provider (`by: model`) or the user (`by: user`); a model `then` decision sees its
  question, the stage's outputs, and the agent's summary, and an `if` sees its question without them. A low-confidence, refused, failed, or invalid model answer, or a
  `limit` reached, puts the same question to the user. The agent puts every question to the user with the asking stage
  and where each answer leads, opening the main item it is about unless `workflow.openReviewItem` is off.
- **UI** — the session list's status line shows `<stage> · <activity or run state>`; a run waiting on the user's
  reply or decision, or a paused run, sits under *Needs you*. Inside nested stages the stage is a path with each repeat's
  entry: `group 2/5 › review`. The agent pane draws the run as a rail in its conversation, a row per stage visit that
  folds once the next starts, with a frame around the rows of the working stage and of the one the reader opened, and
  its header as a bar of a block per stage; a finished run ends with a closing summary.
  See [workflow-run-rail](workflow-run-rail/design.md).

- **Starting from the composer** — the new-session composer's workflow field, suggested from the prompt by the
  decision provider, at Start if not before, and started with the prompt and its images. See
  [new-session-workflow-picker/design.md](new-session-workflow-picker/design.md).

Not built yet: `check`, a stage that runs in its own session, run history, suggestions, and model overrides on decisions.

## Purpose

A workflow is a user-defined, multi-stage process a session runs — e.g. *spec → implement → independent review →
record proof → draft PR → address PR feedback*, or Kiro-style *requirements → design → tasks → implement each*. Weavie
ships no opinion about the process; it ships a small engine plus example workflows the user forks.

Prompt-only processes (skills, slash commands, markdown playbooks) fail over long sessions: a skill body is truncated or
dropped after compaction, conversation-only state ("which step are we on") is summarized away, and an agent declares
done early. Every reliable long-running harness keeps the step state outside the model and verifies "done" outside the
model's word. So **Weavie owns the run; the agent fills each step.** Anything a workflow depends on — position,
iteration, typed outputs, decisions, checks — is held by Weavie. The agent only produces the content of a step.

## Concepts

- **Workflow** — a YAML definition: inputs and ordered stages.
- **Run** — one execution of a workflow, owned by a session and persisted with it. A session hosts many runs over its
  life; at most one is live at a time, and a continuation replaces it with the run it starts.
- **Stage** — one unit of a run. It does work (`run`) or holds stages (`stages`); `check` and `then` decide what
  happens after.
- **Decision** — a question with choices, answered by a model or by the user (`by`). `if` and `then` take one;
  approvals are decisions the user answers.

## Architecture

The engine is its own project, `src/Weavie.Workflows`, with no reference to Weavie.Core: the YAML reader, schema and
diagnostics, definitions, catalog (built-ins embedded; personal and repository directories passed in), transitions,
runner, stage block, and the run's persisted form. It meets its owner only through seams it defines:
`IWorkflowRunStore` (persistence), `IWorkflowDecider` (model decisions), `IWorkflowFileReader` (evidence text),
`IWorkflowRunPort` (deliver a turn, notify the user), and one `WorkflowEnvironment`: the session worktree, the
`WorkflowVocabulary` (the host's name and the tool and command names written into agent-facing text), each run's
documents directory, and the settings the engine reads per use. A value the engine needs from its host is a member of
that environment, never another parameter. A `WorkflowFileScope` names the folders a run's file values may live in (the
worktree and the run's documents directory) and is the only path rule. Only the types those seams and the catalog expose
are public. Weavie.Core holds the adapters in `src/Weavie.Core/Workflows` — `WeavieWorkflows` builds the environment from
the settings store and the MCP tool and command constants, and the catalog over `~/.weavie/workflows` and the
repository's `.weavie/workflows`; Hosting wires one runner per session.

Engine tests build their environment, state machine, and start request through `TestWorkflows`, and Core and Hosting
tests through `WeavieWorkflows.Environment`, so a new member is added in one place per assembly.

```mermaid
flowchart LR
  subgraph Engine["Weavie.Workflows"]
    Catalog[WorkflowCatalog] --> Runner[WorkflowRunner]
    Runner --> Transitions[WorkflowTransitions]
    Runner -. seams .-> Seams["IWorkflowRunStore · IWorkflowDecider · IWorkflowFileReader · IWorkflowRunPort · WorkflowEnvironment"]
  end
  subgraph Core["Weavie.Core adapters"]
    Store[WorkflowRunStore<br/>JsonDocumentStore] --> Seams
    Decider[ModelWorkflowDecider<br/>decision service] --> Seams
    Registry[SessionWorkflowRegistry + MCP tools]
    Summary[WorkflowRunSummary<br/>phase × session status]
    Turns[WorkflowKickoffTurns<br/>kickoff ↔ agent turn]
    Words[WeavieWorkflows<br/>environment, catalog] --> Seams
  end
  subgraph Hosting["Weavie.Hosting"]
    Session[HostSession.Workflow<br/>port: turn delivery, notices] --> Seams
    Wire[HostCore.Workflows<br/>commands, status/run]
  end
  Registry --> Runner
  Wire --> Summary
  Session --> Turns
```

## Definitions

### Location and precedence

| Scope | Path | Notes |
| --- | --- | --- |
| Built-in | shipped with Weavie | the processes most work runs through; never edited in place |
| Personal | `~/.weavie/workflows/*.yaml` | |
| Repository | `<repo>/.weavie/workflows/*.yaml` | |

A matching `id` in a more specific scope overrides a less specific one: a repository applies to one project, personal to
every project, built-in to everyone (repository > personal > built-in). Forking copies a valid workflow into a more
specific scope under the same id, through `forkWorkflow`; it never overwrites. A shadowed workflow stays visible in
`listWorkflows` and the picker, labelled with what shadows it. Weavie treats every opened folder as trusted, so
repository workflows run like any repository file; a trust flag for repositories is deferred.

### Authoring

Workflows are written by the agent, not by hand. The registry exposes:

- `getWorkflowSchema` — the JSON Schema of the format, so the agent reads the real field list instead of recalling one.
- `validateWorkflow(id | text)` — positioned errors and advisory warnings. Model questions flag unreferenced `files`
  outputs and literal/composed paths that supply no contents, as well as questions with no referenced context or
  stage outputs. Stage prompts that ask the agent to check on a timer, without arming a script, are flagged too.
  `text` checks proposed YAML without touching any file; `id` checks the saved winner. Structural errors stop later
  checks. Warnings never make a file invalid or prevent saving and running it.
- `listWorkflows` — every resolved workflow with scope, path, and validity, plus the personal and repository folders
  this host reads.
- `forkWorkflow(id, scope)` — copies a valid workflow, including a built-in, into a more specific scope and returns the
  path. The host writes the file, so a repository fork shows in the Uncommitted and Branch views, not the agent-edits
  review.

Agents edit workflow YAML with their normal edit tools; nothing enforces how. See
[workflow-editing-tools](workflow-editing-tools/design.md).

The vocabulary is deliberately small and unlike GitHub Actions, so an agent has nothing similar to drift toward.

**The authoring prompt.** A bundled prompt, `author-workflow`, carries the judgment the schema can't. It triggers
without an explicit command the same way issue reporting does: the always-injected embedded-agent guidance
(`EmbeddedAgentGuidance`) says *when the user asks to create, fork, change, or improve a Weavie workflow, call
`runPrompt` with `author-workflow` and follow it*. **Improve This Workflow** and the workflow suggestion cards prefill a
request that lands on the same prompt. It holds guidance only; the field list stays in `getWorkflowSchema`, so the two
never drift. It tells the agent to:

- Interview the user about how they actually work, and model that process. Built-ins are references for the format,
  not templates; when creating a process, fork one only when it already matches what the user described.
- Change the winning file, find folders through `listWorkflows`, and fork a built-in rather than editing it in place.
- Prefer the user's existing skills as stage steps over restating them as prompts.
- Write personal workflows unless the user says the process belongs to the repository.
- Leave `agent` unset unless the user names a model, so a workflow stays portable across providers.
- Keep checks to confirming state, never redoing work; put long work in `run`.
- Choose each step's `context` by the rule in [Choosing context](#choosing-context).
- Put a `by: user` decision where the user wants to sign off and `limit` on every decision that can loop.
- End on a continuation to share a tail between workflows (as both built-ins end on `watch-pr`) instead of copying its prompt.
- Ask about observable criteria, one concern per question. A model decision has no tools or conversation history;
  [what it sees](#choosing-context) is its rendered question and referenced file contents, plus, for a `then`, the
  stage's output values and completion summary. Declare typed values and explicitly reference the files it needs.
- Never encode facts the run already knows (a skipped stage, an output's presence) as a model decision.
- Persist to a file anything a later stage needs from every visit of a repeated stage; a revisit overwrites its outputs.
- Only use commands and flags verified to exist, and check that every file or value a stage uses is produced earlier
  and reachable where it's used.
- Walk through a run stage by stage; with run history, cite the evidence for each change.
- Before saving, pass the complete proposed YAML to `validateWorkflow` as `text` and fix every error. Warnings are
  flags for judgment; intentional warnings may remain unresolved. Save with a normal edit or write tool, not a script.

**Edit Workflow** opens the YAML in the editor; the same schema drives inline diagnostics. Saving is never blocked.
An invalid file is listed as broken (with its error) in the picker and cannot start; a run executes the definition
snapshot it started with, so editing a file never changes a run in flight. A visual viewer is deferred.

### Format

```yaml
id: <kebab-case>                 # unique within its scope
description: <one line>          # shown in the picker; read by the workflow suggestion
inputs: { <name>: <type> }       # `?` suffix marks optional; a workflow the composer starts declares none
agents: { <name>: <agent> }      # optional; `{ provider, model, options }`, all provider-native
stages: [<stage>]
summary: true | false | <text>   # optional; the closing summary asked for once the run is done (default true)
```

**Stage**

| Field | Meaning |
| --- | --- |
| `id` | unique within the workflow file |
| `if` | a yes/no decision; on no the stage is skipped and the run moves to the next sibling. Text is shorthand for a question the model answers. |
| `run` | the work step; a stage has exactly one of `run`, `stages`, or `workflow` |
| `stages` | stages it holds, run in order; it finishes when their list finishes |
| `agent` | the name of an entry in the workflow's `agents` that runs the stage's conversation ([workflow-agent-selection.md](workflow-agent-selection.md)) |
| `role` | a role the user fills per provider, e.g. `planner`; a stage takes `agent` or `role`, not both |
| `context` | `continue`, `fork`, `fresh`, or `{ reuse: <stage> }` naming a `fork` or `fresh` sibling, relative to the conversation the stage sits in; a reusing stage takes no `agent` or `role` |
| `outputs` | on a stage with `run`, `{ <name>: text \| url \| list \| files \| pr }` its agent must report; on a stage with `stages`, `{ <name>: "{{<stage>.<output>}}" }` naming the output of one of them it copies |
| `foreach` | one reference to a `list` or `files` value: the stage runs once per entry, in order; `{{<stage>.item}}` and `{{<stage>.index}}` name the entry inside it |
| `check` | step that must pass when the stage completes (see [Completing a stage](#completing-a-stage)) |
| `then` | what follows: a sibling, `done` (finishes the list the stage is in), or a decision whose `choices` map each answer to a sibling or `done` |
| `workflow` | `{ id, args }`: continue the run in that workflow ([Continuation](#continuation)), `args` giving each of its inputs by name as a template; top-level stages only, with `id` and `if` |

Stages advance in order unless `then` says otherwise; a skipped stage falls through to the next sibling. A stage reads
its siblings' outputs, everything the stage holding it can read, and the entry of each repeated stage holding it; a
stage with `stages` also reads theirs in `outputs` and `then`. From outside, a repeated stage's output holds one value
per entry, rendered as one labelled block each and read as one flat list by `foreach` and decision evidence. Its own
`if`, `then`, and `limit` apply once to the whole repetition.

**Decision** (`if` takes `ask` and `by`; `then` takes all four)

| Field | Meaning |
| --- | --- |
| `ask` | the question; may reference values |
| `choices` | each answer and the stage (or `done`) it leads to; an answer leading back to the current stage reopens it with a short turn carrying the answer and any feedback. Feedback toward another stage travels with the run until a stage opens (a model `if` on the way sees it too); with no stage left it opens the closing summary's turn, or the finished notice when the workflow asks for no summary. |
| `limit` | how many times in a row the model may answer this decision before an answer that leads back to it, with no other decision on the way, puts the question to the user instead; an answer that leaves the loop is always taken. The count restarts when the user answers any decision or another stage's `then` decision is answered, so it caps every loop through this decision (alternating answers included) without accumulating across separate passes. Model-answered decisions only; on `by: user` it is an error. |
| `by` | `model` (default) or `user` |

**Work** (`run`)

| Field | Meaning |
| --- | --- |
| `skill` / `prompt` | what to run; `skill` is sent as the provider's real slash command (`/spec <args>`) |
| `args` | text passed to the skill |

Templates reference `{{run.prompt}}` (what the run was started with), `{{inputs.<name>}}`, `{{<stage>.<output>}}`,
`{{<stage>.item}}`, `{{<stage>.index}}`, and `{{run.documents}}`. The `run` stage id is reserved. There is no expression
language.

### Defaults

| Step | `agent` | `context` |
| --- | --- | --- |
| `run` | the session's agent | `continue` |
| `check` | the session's agent | `fork` |
| model decisions | the `inference.decisionProvider` decision provider: the agent (the one branch naming uses) or a decision model ([inference-providers.md](inference-providers.md)) | — |
| any other agent step | as written | `fork` |

Nothing defaults to `fresh`: a step missing context it needed fails invisibly, while a fork's cost shows in run
history. `fresh` is for deliberate independence (a reviewer that must not inherit the author's assumptions).

- `continue` runs in the conversation the stage sits in: main at the top, or its holding stage's.
- `fork` copies that conversation with `session/fork` on every visit, once its turn has ended; its outputs and summary
  return to it. A fork that names no agent runs on the model of the conversation it copies.
- `fresh` starts a conversation seeded with the step's prompt or skill, arguments, and stage context on the stage's
  first visit, and continues it on every later visit, however the run arrives.
- `{ reuse: <stage> }` continues the conversation that stage last opened, on that stage's agent, for a return with
  its own prompt or `limit`. Arriving first, it opens one as that stage would.
- A forked or fresh step's conversation is drawn on the run's rail after its stage's row, never as a card, with its
  approvals visible under the row; nobody types into it. A conversation stays open between visits and closes when
  the record that owns it ends: an entry of a repeated stage when the entry finishes, any other when the run ends. Each visit runs in main's
  permission mode, and a turn that continues earlier work says so in its stage block. Losing it during a visit
  pauses the run; Resume restores it after an agent restart or reload. One that can't be continued is replaced by a
  new one, with a line in main's transcript, except a stage with `stages` whose stages already used it: the run pauses
  naming what was lost, and Resume continues in a new one. Terminal Claude refuses both contexts.
- A `fresh` step whose agent is on another provider runs with no card, on a process per turn, and a turn that leaves
  the stage open pauses the run. See
  [a stage on another provider](workflow-agent-selection.md#a-stage-on-another-provider).
- All three share the worktree; files are never forked.

#### Choosing context

Ask whether later steps — and the user — need *how* the step did its work, or only *what* it produced.

| Use | When | Examples |
| --- | --- | --- |
| `continue` | the user converses in the step, or later steps build on its reasoning | spec interview, implement, fix review findings |
| `fork` | the step needs everything so far, but only its result matters afterward | record videos, gather review findings, research, a check |
| `fresh` | the step must not inherit the author's assumptions, or its inputs fully describe it | an independent review, one `foreach` item whose context is on disk |
| `{ reuse: <stage> }` | a later step checks or extends that stage's own work | re-check fixes against the review that found them |

The user talks only to main, so a step the user converses in needs `continue`; prefer it too when the step's reasoning
belongs in main's continuing context.

A model decision runs with no tools. It sees its rendered `ask`, explicitly referenced file contents, the stage's
output values, and the completion summary with user feedback. An `if` is asked before its stage runs, so it sees no
summary or output values: only its question, referenced file contents, and user feedback. It receives no
conversation transcript. The summary is the uniform channel for what the agent did, for terminal Claude and ACP
agents alike.

### Agent options

An agent's `options` are passed through untouched and validated when the stage starts against what that provider advertises
(ACP config options; Claude's own switches). An unknown option or value fails the stage loudly, naming what the
provider supports. A model that only answers typed choices (e.g. Jev, OpenAI Decisions) is valid only on decisions;
this is checked at load. Provider-native ids are never inferred. Built-in workflows name no model: `spec-driven` runs
on the `planner`, `builder` and `reviewer` roles, which the user fills per provider, and `basic-task` on the session's own model with its review on `reviewer`.
Which model and provider run each step,
and how a stage switches the model on the session's conversation, is designed in
[workflow-agent-selection.md](workflow-agent-selection.md).

## Starting a run

Every run has a **prompt**: the text and images it was started with, read by templates as `{{run.prompt}}`. Its
images are saved under `prompt/<run-id>/` in the run's [shared documents](#shared-documents). Each conversation receives
them with its first stage turn that reads the prompt; revisions reuse them, and a replacement child receives them again.
A workflow that reads the prompt refuses to start without one.

- The new-session composer has a **workflow field** after the branch field, listing the workflows a prompt alone can
  start: each valid one that declares no `inputs`, and each broken one as unavailable with its error.
  `workflow.default` sets the initial value. While the user types, the picker samples the latest nonempty
  draft every two seconds until either a workflow or No workflow is selected. It coalesces edits during a request and also checks on blur.
  A manual pick takes precedence. The provider sees the offered workflows and judges whether any fits the request.
  At `workflow.suggestionConfidence` (default 0.70), a positive answer selects the sole workflow or asks which
  workflow fits best. A confident negative selects No workflow. An uncertain answer or an incomplete draft leaves the picker open to another sample.
  Each scored decision and its outcome appear in the host log. Start keeps the settled choice. If the choice is
  unresolved and the submitted text still needs judging, Start requests a suggestion and waits for it. The selected
  workflow receives the complete prompt and its images. A failed suggestion, or a workflow with a role that
  still needs a model, refuses the start and shows why in the field.
- `weavie.session.new` takes `workflow`, with `prompt` and `attachments` as the run's prompt and `inputs` for a
  workflow that declares them, so an agent can start a session running any workflow.
- **Run Workflow** starts a workflow in the current session, with `prompt` and `inputs`.

## Shared documents

Every root run gets a documents folder outside all worktrees, under the host workspace's
`~/.weavie/workspaces/<id>/workflow-documents/<run-id>`. `{{run.documents}}` resolves to its absolute path in
prompts, skill arguments, and questions. The folder is created before the first stage starts; failures prevent the
run from starting and report the path and reason. Its path is saved with the run and restated in agent turn context.

```yaml
stages:
  - id: design
    run:
      prompt: "Write {{run.documents}}/design.md and report its absolute path."
    outputs: { design: files }
```

Sessions created through `weavie.session.new` or `weavie.session.fork` inherit the invoking session's documents,
regardless of which session the user is viewing. Their workflow runs use the same `{{run.documents}}`; plain sessions
receive the directory in their turn context. Descendants inherit it too, without passing paths as inputs. Existing
sessions merely selected by a creation command keep their own context. Automatic child-workflow stages remain deferred.

Shared files open and save through the editor's normal absolute-path support. Typed `files` inputs and outputs accept
absolute files contained within the granted documents directory as well as existing worktree-relative paths. Unrelated
absolute paths and traversal outside either scope are rejected. A directory reference supplies a path, not contents;
model decisions still require an explicit `files` reference to receive evidence. Containment remains lexical, not a
symlink sandbox. Shared edits use ordinary file semantics; Weavie does not serialize concurrent appends or edits.

The directory survives completion, cancellation, unloading, and recreation. It is deleted automatically when the last
referencing session is deleted or replaces its run. A parent's deletion or replacement cannot delete documents still
used by a child. Temporary references protect sessions being created, including failed creation. On host startup,
ownership is rebuilt from persisted sessions and runs, including dormant sessions, and orphaned directories are removed
from the managed documents folder only. Invalid ownership records stop cleanup with a visible error; deletion failures
also report an error and are reconciled on a later startup. Worktrees are never scanned for this cleanup.

## Running a stage

Each turn during a run carries a short **stage block**: run, stage, expected outputs, and how to complete. Weavie
appends it to every prompt it sends an ACP agent, and adds it for terminal Claude through a `UserPromptSubmit` hook on
the hook bridge. The next turn always restates the stage, so compaction cannot lose it. A `skill` stage's opening
turn is the provider command as the first block with the stage block after it, which agents read as the command plus
context; other provider commands the user sends stay a single block.

A stage's turn is owed by the run until it is handed to the agent: it is sent only if, at that moment, the run still
owes exactly that turn, so a cancel, pause, or newer turn retires it. An owed turn survives a restart and is sent
again on reload. A paused run's reason, a question awaiting the user's answer, and a saved run that couldn't be loaded
travel with the session's run line, in the session list's tooltip.

A stage whose agent is idle is **waiting on you** — the agent asked a question, proposed an approach, or is
interviewing you. Weavie does nothing on turn end. There are no stage kinds.

Waiting on external events (PR comments, CI, a deployment) is the agent's job. When most checks would find nothing, it
arms a script (`armScript`, see [armed scripts](../concepts/armed-scripts.md)) that polls with no model and wakes it
only when something changes, not its own scheduled wakeups; validation warns on a stage prompt that asks for
timer-based checks. The session's existing `Waiting` status distinguishes "idle with background work pending" from idle,
and the run shows it as *watching in background*; an idle session with a live armed script rests on `Watching` and shows the same. Unloading a session with a waiting run confirms first; a dead agent
process marks the run stalled. Workflow-declared event triggers are deferred.

## Completing a stage

The agent calls `completeStage(outputs, summary)` or `failStage(reason)`. Calls carry no run or stage id: they arrive on
the session's own registry endpoint, which identifies the run by construction. The summary is required: a few
sentences on what the stage did and found, which the stage's own model `then` decision reads.

```mermaid
flowchart LR
  C[completeStage] --> O{outputs match<br/>declared types?}
  O -- no --> R[reasons returned to the agent<br/>stage stays open]
  O -- yes --> K{check passes?}
  K -- fail --> R
  K -- pass --> T{then}
  T -- stage id / done --> N[next stage]
  T -- decision --> D{answered by}
  D -- model --> N
  D -- "user, or model below threshold / refused / failed / at limit" --> U[asks the user]
  U -- answer --> N
```

- Checks run **only** on `completeStage`, never on turn end.
- A check is a step that returns `pass` or `fail` with a reason. What it can verify depends on what runs it: the
  default (a fork of the session's agent) can inspect the worktree; a tool-less model can only judge text.
- A check confirms state, it doesn't redo work: "the tests the agent ran are green and everything is pushed", not
  "run the full suite". Long work belongs in `do`. A check that runs long is a defect in the workflow, and run
  history shows its duration.
- Rejections count toward `workflow.maxStageAttempts`; hitting it pauses the run and notifies the user.
- `failStage` pauses the run with the reason.
- **Finish Stage** asks the agent to wrap up and call `completeStage`; the check still runs. **Skip Stage** advances
  without checking and is recorded.

### Decisions

`ModelWorkflowDecider` asks the decision service one choice question over the prepared evidence and returns the
top label at its probability ([inference-providers.md](inference-providers.md)); it records how long each
agent-answered decision took in the workspace's decision history. A decider returns an allowed choice and finite
numeric confidence in `[0, 1]`, or refusal/failure. The engine validates the answer and compares confidence with the live `workflow.decisionConfidence` setting (default `0.7`),
or the decision's optional `confidence:` override. Both model `if` and `then` support overrides; `by: user` rejects
them. Each attempt captures its threshold before inference; changes affect subsequent attempts. Equality routes.
The threshold is never included in the model prompt.

Lower confidence, refusal, provider failure, invalid choice/confidence, or a reached `limit` puts the same question
and choices to the user, with the reason. Every question to the user tells the agent the asking stage and each choice's
description with where it leads; a handed-over model question also says the workflow normally decides it and why it
couldn't, and the agent opens with that reason in one line. Low-confidence reasons include the value and threshold. Values are never
clamped. Failed or low-confidence attempts do not count as routed model answers. There is no implicit or reserved
`unsure` answer: an explicitly declared label of that name behaves like any other choice.

Choices accept plain destinations or descriptions, including mixtures:

```yaml
then:
  ask: Does every required check pass?
  confidence: 0.9
  choices:
    approve: { then: build, description: Every required check passes. }
    revise: { then: draft, description: At least one required check fails. }
```

Descriptions are plain text saying what makes a label the answer. The model receives labels and descriptions, never
routing destinations, so a bare label such as `clean` leaves it guessing which answer to the question the label
stands for: measured on TypeSafe Jev, "Does the report list an open bug or warn?" over a report with one open warn
scored `fix` 0.70 with bare `clean`/`fix` labels and 1.00 with described ones. Validation warns at each model
`then` choice that has no description, unless the labels are `yes` and `no`, which answer the question as asked.
A yes/no question says what makes each answer and asks for the fact directly, never its negation, over evidence
that settles it. basic-task's review gate asked "Is it anything other than a typo, comment, formatting, docs, or CI
configuration change?" over the change's kind alone and scored `no` 0.85 for a bug fix. It now asks whether the
change needs a code review over a scope the change stage reports (what changed, how many files and lines, whether
logic or behaviour changed), and says which changes do; over fourteen sample scopes the right answer scored 0.86 or
above.
The agent provider returns strict JSON with one probability per label, such as `{"approve":0.91,"revise":0.09}`;
probabilities are estimated from evidence, not assigned a constant.

A model `ask` that references a `files` input or output receives each file's complete current text as separate,
path-labelled evidence. Inputs, current-stage outputs, and earlier-stage outputs work alike. Paths resolve inside
the session worktree or its shared documents folder and normalized duplicates appear once, in reference order. The question and output values
keep their path labels. Initial `files` validation still requires existing, non-empty files; a later empty file
contributes empty text. Text readability uses the shared content decoder, including BOM support, not extensions.

```yaml
run:
  prompt: Write the review.
outputs: { review: files }
then:
  ask: "Does {{draft.review}} document every required check?"
  choices: { yes: build, no: draft }
```

If any referenced file is binary, missing, or unreadable, the whole question goes to the user with its path and
reason; no partial evidence reaches a model. Absent optional inputs and empty file lists add no contents. Missing
stage output values retain the existing pause behavior. Invalid file paths escalate instead of escaping the worktree.

Only explicit references to `files` values trigger reads. Literal paths, paths composed from text references,
unreferenced file outputs, URLs, and document links are not expanded. No workspace scan or linked-resource fetch
occurs. User decisions do not prepare evidence.

Validation warns at a model `then.ask` for each current-stage `files` output it does not reference. Model `if` and
`then` questions also flag recognizable literal/composed paths, including `README.md`, `docs/review.md`, Windows
paths, and `{{draft.directory}}/review.md`. Appending a path or extension to a `files` reference does not select a
different file. Plain references and HTTP(S) links do not trigger the path flag. These checks inspect declarations
and template syntax only; they never read files or evaluate runtime values. The heuristic can flag intentional
prose such as `yes/no`; authors may ignore it. User decisions receive neither evidence flag.

The engine prepares evidence and runs inference under one pending attempt, outside its state lock. Cancellation
retires the attempt; late reads or model results cannot affect a newer one. File bodies are never persisted in run
state. Resuming a saved model decision rereads current files and the live confidence setting. Reads are not an
atomic snapshot across files, synchronous reads cannot be interrupted, and path containment is lexical rather than
a symlink sandbox. Complete evidence is sent without a local prompt cap; provider rejection reaches the user.

A `by: user` decision always goes to the user. The agent relays the user's answer with `weavie.workflow.answer`
(run id, choice, and the user's own words as feedback) and never answers for them. Human answers bypass model
confidence checks. Future decision-provider adapters translate prepared requests and results; the engine owns
confidence policy. This change adds no Jev or OpenAI provider.

Every question reaches the user through the agent. A question asked as a stage completes rides the `completeStage`
reply; any other (a model decision handed over, an `if`, one reached by an answer, resume, or jump) is a turn the run
owes the agent, retired like a stage's. Both tell the agent that the user may be reading the question on its own, with
earlier stages' replies and findings folded out of view. When `workflow.openReviewItem` is on, both also tell it to
open the main file the question is about with `openFile`, `preview: true`, `rendered: true`, and `focus: true`, and
link any others in its reply. `rendered` shows a file's rendered view when it has one (Markdown, HTML, SVG); any other
file shows its source. Stages that just run and decisions the model answers open nothing, and workflow authors write
nothing for this. The preview tab is reused across opens. `openFile` lands in the agent's own session: in a session
the user isn't viewing, the tab waits there and shows when they switch to it. In the session they are viewing,
`focus: true` selects the requested tab and focuses the editor, including when another tab is being edited. Without
`focus`, `openFile` preserves keyboard focus and only adds the tab while the user is typing in the editor.

## Continuation

A top-level stage with `workflow` continues the run in another workflow: reaching it, once its `if` says yes, ends the run as done and
starts that workflow in the same session and conversation. Nothing returns to the run that ended. Design and
requirements: [workflow-continuation](workflow-continuation/design.md).

```yaml
- id: watch
  workflow:
    id: watch-pr
    args: { pr: "{{draft-pr.pr}}" }
```

- **Checked at start** — the catalog checks each continuation against the winning workflow of that id: it exists, is valid,
  and takes exactly the `args` given, and the chain never loops. A workflow's roles and its need for a prompt include
  its whole chain's, so a start is refused before the first stage when anything in the chain can't run.
- **Args** — an arg that is one reference passes that value with its type; any other is rendered text.
- **Carried over** — the documents folder, the prompt and its images (not sent again), the session's own control
  values, and any user feedback or stage report still owed.
- **Ending** — the run that ends asks no closing summary; its last row reads `continued in <workflow>`. The new run
  is a new block on the rail, and the header and status line follow it.
- **When it can't start** — the run pauses at the continuation stage with the reason, and Resume tries again. Jump to the
  stage and a reload mid-continuation continue again; a cancel in between drops it.

### Run state

Run state is distinct from session status: an idle session is not a finished task.

| State | Meaning |
| --- | --- |
| `running` | a stage is open and the agent is working |
| `waiting-on-user` | a stage is open and the agent is idle |
| `needs-answer` | a decision waits for the user's answer |
| `watching` | a stage is open and the session is `Waiting` on background work or the run's next turn, or rests on `Watching` with a live armed script |
| `paused` | `workflow.maxStageAttempts` or `failStage` needs the user |
| `stalled` | the agent process ended with a stage open |
| `done` / `cancelled` | terminal |

Each run is persisted with its session. A workspace-level **run registry** resolves a run by id and publishes its state
changes; the session rail, attention notifications, and the agent (`getRun`, `listRuns`) all read it. `done` raises an
attention event.

## Commands

All unbound by default and reachable from the palette, user keybindings, and agents: **Run Workflow**, **Edit
Workflow**, **Answer** (with feedback), **Finish Stage**, **Skip Stage**, **Retry Stage**,
**Jump to Stage**, **Pause Run**, **Resume Run**, **Cancel Run**, **Improve This Workflow**.

Every run command takes an explicit run id, so a command never acts on whichever run happens to be newest.

## Visualizing a run

A run reads as one thing in the session's own conversation, not as a log of the turns Weavie sends. The design and its
decisions are in [workflow-run-rail](workflow-run-rail/design.md); the behaviors in its
[requirements](workflow-run-rail/requirements.md).

- **Session list** — no new rows, nesting, or indentation. A session in a run uses its existing status line for the
  run's stage and state (`review · needs your answer` instead of `idle · 5m ago`); the full pause reason is its
  tooltip. Runs that need the user join the Needs you group. Child sessions are ordinary sessions.
- **Questions for the user are a conversation, not cards.** The agent asks in its own words, the user replies however
  they like, and the agent relays the chosen answer and any feedback through `weavie.workflow.answer`. The stage
  block tells the agent never to answer for the user.
- **Rail** — after the prompt that started it, the run is a title row and a row per stage visit on one line: the
  stage, what it came to (the first line of its completion summary, skipped, or why it paused) and how long it took,
  nested under the groups and task lists holding it. The turns Weavie sends are never drawn as prompts, and a stage in
  its own conversation is drawn after its row instead of as a card. A finished stage folds to its row once a later
  stage starts or its group asks a question about it, whose box then carries the findings the stage pinned, unless the
  reader is scrolled away from the bottom; clicking opens it in a frame. Pending questions from a folded stage name
  their source and stay actionable in journal order. Choosing an option leaves a compact row with the question, answer
  and source stage. Opening it shows the original options. A late answer and the agent’s replies stay together where
  the user answered, even when both stages fold. A question closed when its workflow ends shows why it can no longer
  be answered.
  `agent.foldWorkflowStages` turns folding off. Rewind and `/clear` cut the conversation, never the run, whose rows are
  recorded again after the cut.
- **Agent pane header** — a bar of a block per stage with work (a task list's tasks as smaller blocks), coloured done,
  working, needing the user or paused, then the stage it stands at; each block's tooltip names its stage and outcome,
  and clicking one shows its row (`weavie.workflow.revealStage`). A finished run keeps its bar until another starts.
  The terminal Claude header shows the same bar without the click.
- **Working line** — while main is idle and a stage works in its own conversation, the turn activity line in the
  transcript, under that stage's row on the rail, names the stage; the name jumps to its row. Any side conversation
  gets the same line, naming its card.
- **Closing summary** — once a run is done, Weavie asks for a summary in the session's conversation unless the workflow
  sets `summary: false`; its text replaces the default request. A cancelled or paused run asks for none.

## Run history and suggestions

Every run keeps a visit log: each pass through a stage, group, task list or task, with its state, completion summary,
times, and rejected attempts; the rail draws it. Loop counts, the user's answers with feedback, decisions with
confidence, and cost are recorded for history. **Improve This Workflow** prefills that history into the session's agent to propose YAML edits — Weavie stores
the signal, the agent reasons ([learn-from-corrections.md](learn-from-corrections.md)).

Two suggestion cards ([suggestions.md](../concepts/suggestions.md)): a workspace with no personal or repository
workflows ("Have the agent build a workflow from how you work"), and a workflow whose runs repeatedly stall or get
rejected at one stage.

## Settings

| Key | Meaning |
| --- | --- |
| `workflow.default` | workflow preselected in the new-session composer; per workspace, falling back to the user's |
| `workflow.maxStageAttempts` | rejected completions before a run pauses |
| `workflow.decisionConfidence` | live finite number in `[0, 1]`, default `0.7`; minimum confidence to advance unless the decision overrides it, and for the composer to apply a role-model suggestion |
| `workflow.suggestionConfidence` | live finite number in `[0, 1]`, default `0.7`; confidence required to use a workflow or select No workflow in the new-session composer |
| `workflow.openReviewItem` | the agent opens the main item a question to the user is about (default on) |

## Naming

Bundled instruction prompts (`report-weavie-bug`, `request-weavie-feature`, workspace setup) are **prompts**, started
through `runPrompt`; "workflow" means only this feature.

## Built-in examples

### basic-task

The shipped [basic-task workflow](../../src/Weavie.Workflows/BuiltIn/basic-task.yaml) investigates the request before implementation.
Any outstanding user decisions, including a requested mockup, go through proposal and user approval in the main conversation.
With no pending decisions the change starts immediately. The independent reviewer receives the agreed choices and artifact paths.
After review and any fixes, the workflow opens a draft PR, records a video for visible changes, and continues in
`watch-pr` with the PR.
The change stage reports its scope, and a small mechanical edit with no change in logic or behaviour skips review, whatever its kind.
Each review finding carries an id and a status of `open`, `fixed`, `rejected` or `deferred` with a short reason.
Review and recheck report an `open` text output, the ids of the findings their decision is about or `none`, and the
decision asks over that output, not review.md in the run's documents, which stays for people to read. `spec-driven`
reviews the same way.

### ship-task

```yaml
id: ship-task
description: Implement one task, get an independent review, record proof, open a PR, then address its feedback.
inputs: { task: text, spec: url? }
stages:
  - id: implement
    run: { prompt: "Implement: {{inputs.task}}. Spec, if any: {{inputs.spec}}" }
    check:
      prompt: Run the tests and the linter. Pass only if both are green and the work is committed.

  - id: review
    run:
      prompt: >
        Get an independent review of this branch's diff against main from a different configured
        agent than yourself (listAgents + consultAgent). Report its blocking findings.
    outputs: { findings: text }
    then:
      ask: "Do these findings contain anything blocking? {{review.findings}}"
      choices: { yes: fix, no: record }
      limit: 3

  - id: fix
    run: { prompt: "Fix these review findings and commit: {{review.findings}}" }
    then: review

  - id: record
    run:
      skill: record-tour
    context: fork
    outputs: { videos: files }

  - id: pr
    run:
      prompt: "Push and open a draft PR. Embed these videos: {{record.videos}}"
    outputs: { pr: pr }

  - id: respond
    run:
      prompt: >
        Monitor this PR for new review comments in the background until it merges. For each, make
        any code change it needs and commit, then draft a reply into my pending review — never
        submit it. Call completeStage when the PR merges.
```

### spec-driven

The shipped text is [`src/Weavie.Workflows/BuiltIn/spec-driven.yaml`](../../src/Weavie.Workflows/BuiltIn/spec-driven.yaml): an interview, then a
design, requirements and task list approved together in one question, then the same review, draft PR and video stages
as `basic-task`, and the same continuation to `watch-pr`. The design is one plain-language page that says why; it goes in the repository's specs
folder if it keeps one and in the run's documents otherwise.

The shipped `spec-driven` repeats one `implement` stage over the approved task list with `foreach`, on this branch.

### watch-pr

The shipped [watch-pr workflow](../../src/Weavie.Workflows/BuiltIn/watch-pr.yaml) takes a pull request as `pr` and
watches it with the script library's `watch-pr` script, fixing each failing check and bringing each comment to the
user, until its checks are green. It names no role, so it runs on the session's own model. Both built-ins end on it;
an agent starts it on an existing pull request with Run Workflow and `inputs: { pr: <url> }`.

### diagnose

```yaml
id: diagnose
description: Investigate a reported problem, then continue in basic-task or spec-driven by complexity.
stages:
  - id: research
    run:
      prompt: >
        Investigate "{{run.prompt}}" with whatever observability and chat tools you have (logs,
        metrics, Slack threads). Change no code. Report the likely cause, blast radius, and files involved.
    outputs: { findings: text }
    then:
      ask: "How involved is the fix for: {{research.findings}}"
      choices:
        simple: { then: quick, description: A contained change with no design question. }
        complex: { then: spec, description: It needs a design agreed before coding. }

  - id: quick
    workflow: { id: basic-task }

  - id: spec
    workflow: { id: spec-driven }
```

Both continuations keep the run's prompt, and the research stays in the conversation they continue.

## Personal example: Notion spec

Uses the user's own `/spec` and `/implement-task` skills, with a personal fork of `ship-task` whose `implement` step is
`run: { skill: implement-task, args: "{{inputs.spec}} {{inputs.task}}" }`.

```yaml
id: notion-spec
description: Interview me into a Notion spec with a task list, then ship each task in its own session.
inputs: { idea: text }
stages:
  - id: just-ship
    if: "Is {{inputs.idea}} small enough to ship without a written spec?"
    workflow: { id: ship-task, args: { task: "{{inputs.idea}}" } }

  - id: spec
    run:
      skill: spec
      args: "{{inputs.idea}}"
    outputs: { notionUrl: url, tasks: list }
    then:
      ask: Approve the spec at {{spec.notionUrl}}?
      by: user
      choices: { approve: build, revise: spec }

```

Shipping each task in its own session needs a stage that starts sessions, which is [deferred](#deferred).

## Integration tests

Full-stack on `headless` ([integration-testing-strategy.md](integration-testing-strategy.md)): the fake agent calls
`completeStage`, a fake inference provider answers model decisions, and the static PR fake supplies PR state.

1. **basic-task** — a small mechanical change skips the review, the `pr` output is recorded, and the video stage runs only for a visible change.
2. **spec-driven** — each `by: user` decision waits for the answer; `revise` with feedback reopens the stage;
   `foreach` walks three tasks with per-item progress in the strip.
3. **ship-task** — the model sends `review → fix` three times in a row, then the fourth asks the user (`limit: 3`);
   answering continues to the PR; the `respond` stage shows `watching` while the agent holds background work.
4. **diagnose** — the routing decision picks `quick`; a low-confidence answer puts the question to the user instead of
   advancing.
5. **status line** (`workflow-status-line.spec.ts`, built) — a fake-ACP session runs a two-stage repository workflow
   whose first stage ends in a `by: user` question; its line moves through `implement · …`,
   `implement · waiting on you`, `implement · needs your answer` under *Needs you*, `ship · waiting on you`, and back to
   idle when the run ends.
6. **continuation** (`workflow-continuation.spec.ts`, built) — a run that continues in another workflow ends finished on its `continued in` row, and
   the run it starts follows it on the rail and in the header.

## Deferred

- Repository trust flag.
- Workflow-declared event triggers (`on: pr.comment` fed by the PR monitor); an agent arms a script to wait instead.
- A visual workflow viewer.
- Embedded child runs, which return to the stage that started them; a continuation covers every current use.
- `in: new-session` (a stage that starts each run in a session of its own, for one branch and PR per task), and the
  `wait` and `milestones`/`reaches` a parent would wait on. Possibly never.

Provider agent files (`.claude/agents`, `.codex/agents`) are not supported: they are provider-specific, and a prompt
can already ask the agent to use one.

## Open questions

- `completeStage` waits for its check. Claude over ACP aborts an HTTP MCP call that sends no response headers within
  60s, so the response must stream (SSE) rather than return headers only when the check finishes.
- Fork support for terminal Claude: `--fork-session` starts a separate process outside the PTY pane.
- Skill stages on codex-acp: a stage's opening command is followed by the stage block. claude-agent-acp runs the
  skill and sees the block (verified against 0.99.1); codex-acp is unverified.
