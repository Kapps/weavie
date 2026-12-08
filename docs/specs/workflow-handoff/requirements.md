# Workflow handoff: requirements

Design: [design.md](design.md). Tasks: [tasks.md](tasks.md).

## 1. Format

1.1 A stage has exactly one of `run`, `stages`, or `workflow`. A stage with `workflow` is a **handoff stage**.

```yaml
- id: watch
  workflow: watch-pr
  args: { pr: "{{draft-pr.pr}}" }
```

1.2 `workflow` is a workflow id. `args` maps each input name of that workflow to a template; it is allowed only with
`workflow`, and may be omitted when the target declares no required input.

1.3 A handoff stage takes `id`, `workflow`, `args`, and `if`. Each of `outputs`, `then`, `context`, `agent`, `role`,
and `foreach` on it is an error that names the field.

1.4 A handoff stage sits in the workflow's top-level `stages` only; inside a stage with `stages` it is an error.

1.5 `args` templates read what a `run` prompt at that position reads: `{{run.prompt}}`, `{{run.documents}}`,
`{{inputs.<name>}}`, and the outputs of top-level stages. An unknown reference is the same error as in a prompt.

1.6 The JSON Schema from `getWorkflowSchema` lists `workflow` and `args` with descriptions. `in`, `wait`,
`milestones`, and `reaches` stay unknown keys.

## 2. Checking the chain

The **chain** of a workflow is every workflow reachable from it by handoff stages, resolved by id through the catalog
(the winning scope).

2.1 These are errors on the workflow holding the handoff stage, positioned at the field, wherever the catalog lists
or validates it (`listWorkflows`, `validateWorkflow`, the composer's unavailable reason) and when it starts:

| Case | Error names |
| --- | --- |
| No workflow has that id | the id |
| The target is invalid | the target and its error |
| `args` has a name the target does not declare | the name |
| A required input of the target has no `args` entry | the input |
| The chain leads back to a workflow already in it | the loop |

2.2 Validating proposed text (`validateWorkflow` with text) checks its handoff stages against the catalog the same way.

2.3 A workflow's roles, wherever they are reported or required (`listWorkflows`, the composer's role check, start),
are its own plus those of its chain. A start is refused while any of them has no model, as today.

2.4 A workflow whose chain reads `{{run.prompt}}` refuses to start without a prompt, as if it read it itself.

2.5 The composer offers a workflow by its own `inputs` only; a chain target with inputs does not hide it.

## 3. Running a handoff

3.1 Reaching a handoff stage whose `if` (if any) says yes:

1. renders `args`; an arg that is one reference passes that value with its type, any other is its rendered text;
2. resolves the target through the catalog and prepares it with those inputs, the current run's documents folder,
   prompt, and the session's roles, and asks the session whether it can run it;
3. ends the current run as done, with the stage's visit done and its summary `handed off to <target>`;
4. starts the target as a new run in the same session, with a new run id.

3.2 The new run keeps the first run's documents folder and prompt (text and images; images already sent to the main
conversation are not sent again), and inherits its hold, so the session's own model is restored when the chain ends.

3.3 User feedback owed to the next stage when the handoff happens is delivered with the new run's first stage turn.

3.4 The run handing off asks no closing summary and sends no finished notice. The new run closes by its own `summary`.

3.5 If step 1 or 2 fails (a missing value, the target gone or invalid, inputs rejected, a role unfilled, the session
refusing), the current run pauses at the handoff stage with that reason and no new run starts. Resume retries the
handoff.

3.6 A handoff stage skipped by its `if` behaves as any skipped stage: the run moves to the following sibling, or
finishes normally with its closing summary.

3.7 Jump to a handoff stage performs the handoff. Cancel acts on the live run only; a finished first run is unchanged.

3.8 A session unloaded and reloaded after a handoff resumes the new run; nothing of the first run is replayed.

3.9 Handoffs chain: the new run may itself end on a handoff.

## 4. What the user sees

4.1 The first run's block on the rail ends with the handoff stage's row, outcome `handed off to <target>`, and its
title reads finished. The new run's title row and stage rows follow it. No prompt row is drawn between them.

4.2 The agent pane header's bar and the session status line show the new run from the moment it starts.

4.3 The agent's stage block for the new run's first stage is the ordinary one for that workflow.

## 5. Built-ins

5.1 `watch-pr` is a built-in workflow: input `pr: pr`, one stage `watch` with no role or agent, whose prompt is the
watch prompt the two built-ins hold today with `{{inputs.pr}}` as the pull request. Its description says it watches a
pull request until its checks are green, so an agent picks it for "watch PR #N".

5.2 `basic-task` and `spec-driven` each end on `- id: watch`, `workflow: watch-pr`, `args: { pr: "{{draft-pr.pr}}" }`,
and hold no watch prompt.

5.3 `BothBuiltInsWatchThePullRequestWithTheSameLibraryScript` is deleted. Built-in tests that drive a run to `watch`
assert the handoff: the first run done, a `watch-pr` run at `watch` with `pr` set.

5.4 `watch-pr` is not offered by the composer (it declares an input) and starts through `weavie.workflow.run` with
`inputs: { pr: <url> }`.

## 6. Documentation

6.1 [workflows.md](../workflows.md): "Built so far" lists handoff and `watch-pr`; the stage table replaces
`workflow` + `args`, `in`, `wait`, and `reaches` with the handoff fields; "Child runs" becomes "Handoff"; the root
`milestones` field and the `waiting-on-children` state go; Deferred gains embedded child runs, `in: new-session`,
`wait`, and milestones; the built-in examples show the handoff.

6.2 The `author-workflow` prompt describes a handoff stage wherever it describes stage kinds.

6.3 The pull request states that it stacks on #1399.

## Acceptance

| # | Check | Level |
| --- | --- | --- |
| A1 | Each error of 1.3, 1.4, and 2.1 is reported at its field | reader and catalog tests |
| A2 | A two-workflow chain runs end to end: first run done with the handoff row, second run live with its input, same documents folder and prompt | runner test |
| A3 | A target deleted after the first run starts pauses at the handoff stage; restoring it and Resume hands off | runner test |
| A4 | Feedback given on the answer before the handoff appears in the new run's first turn | runner test |
| A5 | A chain role with no model refuses the start, naming the role | catalog test |
| A6 | Both built-ins, driven to their end, hand off to `watch-pr` with the pull request | built-in tests |
| A7 | The rail shows two titled blocks, the first finished and ending `handed off to …`, the header showing the second run | one e2e spec |
