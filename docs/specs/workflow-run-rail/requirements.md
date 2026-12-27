# Workflow run rail: requirements

Terms: a **visit** is one pass of the run through a stage, group, task list or task. **Main** is the session's own
conversation. A stage **runs in main** when its context is `continue`; otherwise it runs in its own conversation.

```mermaid
flowchart LR
  E[Engine: visit log on the run] --> H[Host: rail publisher]
  E --> W[Run summary: blocks]
  H --> J[Main's pane journal: run row, visit rows]
  K[Kickoff turns: workflow origin] --> J
  J --> P[Projection: run, stage entries]
  P --> C[composeRail: fold, splice]
  C --> V[Transcript rows]
  W --> B[Header bar]
```

## R1 Visit log (engine)

- R1.1 The run records an ordered list of visits. A visit has: id, parent visit, stage id, kind (work, group, task
  list, task), task index and item text for a task, pass number among visits of the same stage under the same parent,
  state, summary, reason, role, context, whether it ran in its own conversation, start time, end time, attempts.
- R1.2 States: deciding, running, asking, paused, done, skipped, left, cancelled.
- R1.3 The engine takes its clock from its environment; tests supply a fixed one.
- R1.4 Transitions:

| Engine transition | Visit change |
| --- | --- |
| a stage with `if` is entered | opened as deciding |
| its `if` is answered no | skipped, closed, with who answered as its reason |
| its `if` is answered yes, or its `then` decision is answered | who answered and how, as its reason |
| a stage with stages begins | a group visit opens |
| a `foreach` stage begins | a task list visit opens |
| a task starts | a task visit opens under the list |
| a stage's turn opens | running; a resume or a revision of the same stage reuses the open visit |
| `completeStage` accepted | summary set; done, or deciding/asking when a `then` decision follows |
| `completeStage` rejected | attempts incremented |
| a `then` answer leads back to a stage | a new visit of that stage with the next pass number |
| a group, list or task ends | that visit closes |
| the run pauses | open leaf is paused with the reason and stays open |
| the run jumps | open visits become left |
| the run is cancelled | open visits become cancelled |

- R1.5 The engine reports progress as one item per work stage as written, in order, flattening groups: stage id, state
  (todo, current, done, skipped, needs-you, failed), outcome (first line of the latest visit's summary), latest visit
  id, and for a task list one sub-item per task once its list is known.

Acceptance: unit tests in `tests/Weavie.Workflows.Tests` cover each row of R1.4 and R1.5 for basic-task and
spec-driven shapes, including a `then` loop (pass 2) and a `foreach` of three tasks.

## R2 Workflow-made turns

- R2.1 A turn Weavie starts for a run is recorded with origin `workflow`, carrying the run id, the visit id and a
  purpose: stage, revise, question, summary or notice.
- R2.2 Workflow-origin turns still receive the reader preferences that user turns receive.
- R2.3 Terminal Claude gets no origin prefix for a workflow turn.
- R2.4 Workflow-origin prompts are not offered in the composer's prompt history.

Acceptance: Core adapter test for the origin mapping; an ACP test that a stage turn carries the preferences.

## R3 Rail rows in the journal (host)

- R3.1 When a run starts, the host appends a run row to main's pane journal: run id, workflow id, state, start time,
  end time, and the prompt and images when the run's session was created with them. A run started in an existing
  conversation carries none: the call that started it already shows its prompt.
- R3.2 On each visit change the host appends a visit row carrying the whole visit. The first row for an id fixes its
  position; the last row gives its content.
- R3.3 Rows are appended outside any turn, so they never join a running turn's items.
- R3.4 Loading a session reconciles against the journal: nothing is appended when the journal is current.
- R3.5 A stage's own conversation is marked as a workflow conversation, so the client does not draw it as a card.
- R3.6 The terminal Claude pane has no journal; nothing is published there.

- R3.7 A rewind or `/clear` cuts the session's conversation but never the run:

| Cut | The run | Its rows |
| --- | --- | --- |
| Rewind | Unchanged at its stage. Every stage conversation is closed, so a stage running in its own conversation pauses as having lost it; a stage in the session's conversation carries on. | Rows after the cut are removed with it, then recorded again after the kept history. |
| `/clear` | Unchanged at its stage. Stage conversations end, so a stage in its own conversation pauses; a stage in the session's conversation carries on with an agent that no longer remembers it. | All rows are removed with the history, then recorded again at the start of the new conversation. |

  A stage's own rows (its prompts, replies and work) that a cut removes are gone for good; its visit row stays, with its
  outcome.
- R3.8 When a run finishes, the host appends an end row once; it marks the end of the run for R4.1.
- R3.9 When a stage in main completes and its `completeStage` reply asks the user a question, the host appends a
  question row naming the visit that asks. It is in the journal before the reply reaches the agent, so what the agent
  says next follows it. Any other question has a turn of its own and gets no such row.

Acceptance: Hosting tests assert the rows and their order for a two-stage run, that reload appends nothing, and the
conversation marker's category. A Hosting test asserts R3.9's row, its place in the turn, and that a rewind past it
records it again. Hosting tests assert R3.7 for a rewind and a `/clear`
with a stage in the session's conversation, and a `/clear` with a stage in its own conversation.

## R4 What a stage owns (client projection)

- R4.1 A stage that runs in main owns main's rows from its stage kickoff to the next boundary: a later stage kickoff
  in main, the first row of a visit that has no kickoff in main, a summary or notice kickoff, or the end of the run.
  A boundary inside a turn moves to that turn's end, after any row the turn's end itself reports; a question row (R3.9)
  is the exception, and gives the asking visit the rest of its turn at once.
- R4.2 A stage that runs in its own conversation owns that conversation's rows from its kickoff to the next kickoff
  there. Main rows during it belong to no stage.
- R4.3 Workflow-origin prompt rows are never drawn as prompts.
- R4.4 A user message inside a main stage's extent belongs to that stage. The count of such messages is the row's
  `N from you` mark.
- R4.5 Findings pinned inside an extent belong to the stage; the row shows `N findings`. The turn's findings are one
  card, in the stage where the first was pinned. A BTW card belongs to the
  stage it was asked in: the one whose extent it falls in; else the stage reached last, when that stage has not spoken
  in main, as one working in its own conversation never does; else the next stage to start. Outside a running run it
  belongs to no stage.
- R4.6 A row belongs to a stage by where it falls as the journal is read in order, whatever kind of row it is: tools,
  replies, thoughts, errors, warnings, cards and the grouped work line alike. It keeps that stage when a later step
  moves it for display, such as a pending approval drawn last, and no grouped work line spans two stages.
- R4.7 A question asked in main about a stage that works in its own conversation owns only its own turn in main.

Acceptance: vitest over recorded event sequences: a continue stage with a mid-stage user message, a fresh stage with a
user message in main during it, a reused conversation split across two visits, a boundary landing mid-turn, and a
question asked mid-turn.

## R5 The rail (client)

- R5.1 Order in the transcript: the prompt that started the run, the run's title row, then visits at their positions.
- R5.2 Title row: workflow id, state (running, needs you, paused, stopped, finished) and elapsed time.
- R5.3 A folded visit is one row: stage id, its outcome, duration. The outcome is the first sentence of the first line
  of its summary. Marks, when they apply: `2nd pass` (pass number above one), the role when the stage ran under a
  role, `N from you`, `N findings`.
- R5.4 A skipped stage is a row reading `skipped` and who said no (`skipped · you answered no`). It opens only when it
  holds rows, such as the question and answer that skipped it.
- R5.5 A row has a fold control only when it holds something to show. A finished task list that ran no task reads
  `none`.
- R5.6 A stage that shows its rows heads a frame around them: the working stage, and a finished stage that is open.
  Its head is a label line (stage id, marks, duration, and `working`, `needs you` or the pause reason while it works)
  over its outcome as a whole sentence. Under the head of a finished stage a closed `Summary` line opens the full
  summary as markdown, when the summary says more than its outcome.

| Stage | Frame |
| --- | --- |
| working | blue outline |
| a stage waiting on the user | amber outline |
| paused | red outline |
| finished and open, or a decision waiting on the user | green outline (the rail's done colour) with a 2px left bar |

- R5.7 Nothing in a frame is indented. Rows of a frame keep their own colours.
- R5.8 A group, a task list, or a task that holds stages is a label over its steps: a ring, its id, its marks and
  duration, with no frame. While it runs it shows no outcome. Its steps sit one step in.
- R5.9 Each run of a group's own rows is a `decision` step inside it, where the rows fall: the question of its `if`
  or `then` and the answer, marked with the prompts and findings that fell in it. While the group waits on it, it is an
  open step that reads `needs you`. Once answered it is a finished step whose outcome is who answered and how
  (`you answered yes`). A visit records its latest answer only, so only a group's latest decision shows one.
- R5.10 A finished stage folds when a later stage's turn opens or a group holding it asks its question, not when it
  completes. A decision folds once a stage of its run has started after it.
- R5.11 Folds are applied unless the reader has scrolled up: such a reader sees no change until they return to the
  bottom. A reply the pane itself holds at its start line does not hold folds.
- R5.12 One folded stage or decision is open at a time. Opening one folds the other; the groups holding it stay open.
- R5.13 A click that opens or folds rows keeps the clicked row at its place on screen.
- R5.14 While a framed stage's head is above the pane's top and its last row still reaches below it, the head is held
  at the pane's top. Folding from the held head brings the stage's row into view.
- R5.15 Subagent cards and BTW cards inside an extent fold with it.
- R5.16 A pending approval inside a current stage that runs in its own conversation is shown under that stage's row.
- R5.17 The working line above the composer names the current stage's row and jumps to it.
- R5.18 With `agent.foldWorkflowStages` off, R5.10 never folds anything, so every finished stage is open; R4.3 still
  applies.
- R5.19 A session with no run renders exactly as today. A run with no visit log renders as today.
- R5.20 A group's question, and any question asked in a completing stage's reply (R3.9), closes the step before it.
  While that step is folded, its findings are drawn at the top of the question's box, whichever conversation it worked
  in; opening the step puts them back. When two questions follow one step, as when nested groups ask in turn, the first
  of their boxes that shows has them. A step's question about itself stays in the step's own box.

Acceptance: a headless e2e spec drives a three-stage run with a review loop through the fake agent and asserts: rows
and marks; that stage one folds when stage two opens; that a group's question folds its last stage and is headed by the
findings pinned there; that a scrolled-up reader's top row does not move; open and
close; reload shows the same rail. The render budget tests pass.

## R6 Header bar

- R6.1 The pane header shows one block per progress item from R1.5, with sub-blocks for tasks, then the current
  stage's id. It replaces the `workflow · stage` text.
- R6.2 Colors: done, current, todo; amber when the run needs the user, with the label `<stage> · needs you`; red when
  failed, paused or stalled. A skipped stage's block is a dashed outline.
- R6.3 Pointing at a block shows its stage id and outcome.
- R6.4 Clicking a block scrolls the transcript to that stage's latest row and opens it. It is one command that takes
  the visit id, is not listed in the palette and has no default key.
- R6.5 A finished run keeps its bar, all done, labelled `done`, until another run starts in the session.
- R6.6 The terminal Claude pane header shows the same bar without the click.
- R6.7 In the compact layout the bar is shown and the label gives way first.

Acceptance: `workflow-status-line.spec.ts` rewritten for blocks, label, amber and red states; a click test; a store
unit test for the wire shape.

## R7 Closing summary

- R7.1 A workflow file may set a root `summary`: absent or `true` uses the default prompt, `false` turns it off, text
  replaces the prompt.
- R7.2 Custom text may reference `run.*` and `inputs.*`. Any other reference is a validation error.
- R7.3 When a run reaches done, including by a jump, and summary is on, Weavie sends one workflow-origin turn with
  purpose summary in main. The run is already done; the turn carries no stage block.
- R7.4 With summary off, the run ends as today, and its finished notice is not drawn as a prompt.
- R7.5 A cancelled, failed or paused run sends no summary.
- R7.6 The summary's reply is ordinary conversation after the rail. It is never folded.
- R7.7 `getWorkflowSchema` and `validateWorkflow` describe and check the field. The built-in workflow files do not
  change.

Acceptance: reader and schema tests for the four forms and the bad reference; transition tests for R7.3 to R7.5; the
e2e spec asserts the summary turn follows the last row.

## R8 Setting

- R8.1 `agent.foldWorkflowStages`, boolean, default true, owned by the device showing the page.

Acceptance: settings test; the display payload carries it; the e2e harness seeds it.

## R9 Removed

- The `workflow · stage` header text and its styles; the rule hiding the run in the compact header.
- Stage cards for workflow conversations, and replying inside one.
- Drawing stage prompts, stage reports and the finished notice as prompt rows.
- The mockup code: the `MOCKUP ONLY` blocks in `src/web/src/agent`, `src/web/declutter.config.ts`,
  `src/web/e2e/zz-*.ts`.

## R10 Documents

- `docs/specs/workflows.md`: Built so far, Visualizing a run, the context notes about cards, the format table
  (`summary`), Run history.
- `docs/specs/workflow-header-status/brief.md`: marked superseded by this folder.
- `docs/specs/conversation-layer.md` and `docs/specs/background-work.md`: where they describe stage cards and the
  working line.
- The author-workflow prompt mentions `summary`.

## Out of scope

A docked graph or ledger; a one-stage view; stage navigation commands beyond R6.4; converting runs saved before this
ships; any change to sessions with no run.
