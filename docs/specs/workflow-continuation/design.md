# Workflow continuation: design

Requirements: [requirements.md](requirements.md). Tasks: [tasks.md](tasks.md). Parent spec: [workflows.md](../workflows.md).

## Goal

Both built-in workflows end by watching their pull request, and each carries its own copy of the same prompt, kept
equal only by a test. Watching should be one workflow, `watch-pr`, that both built-ins end on, and that a user can
also start on a pull request that already exists.

## Approach

A workflow can **continue in** another: a stage names a workflow and its arguments, and reaching it ends the current
run and starts that workflow in the same session, in the same conversation.

```mermaid
flowchart LR
  subgraph R1["run 1: basic-task or spec-driven"]
    a[...] --> b[draft-pr] --> c[video] --> h["watch (continuation)"]
  end
  subgraph R2["run 2: watch-pr"]
    d[watch]
  end
  h -- "pr = draft-pr.pr" --> d
```

## Why not the alternatives

| Alternative | Why not |
| --- | --- |
| Embedded child runs (`workflow` + `in: here` + `wait: done`), as the spec first described | The engine holds one run of one definition per session and looks every stage up by an id unique to its file. Embedding means either a stack of runs or two definitions in one run, plus rules for roles, outputs coming back, the rail, and cancel. Nothing in the goal needs a workflow to return to its caller. |
| A shared prompt fragment both files include | Solves the duplicate text but adds a templating feature, and still gives the user nothing to start on an existing pull request. |
| Continuation as a `then` target on the last stage | A stage skipped by its `if` ignores its `then`. Both built-ins end on `video`, which has an `if`, so the continuation would be lost whenever there is no video. |
| Continuation declared once at the top of the file | Fires on every way a run ends, including an early `done` before the pull request exists. |

A continuation stage costs little because it reuses what is there: one run at a time, a session that already hosts runs one
after another, and a rail that already draws each run as its own block.

## Decisions

Settled in the interview:

| Decision | Choice | Why |
| --- | --- | --- |
| Model for the watch | The session's own model in both built-ins | `watch-pr` names no role, and a stage with no role already means the session's model. No new rule. In `spec-driven` the watch no longer runs on `builder`. |
| When the chain is checked | Once, when the first run starts | A start already refuses a broken workflow or an unfilled role; the same check covers every workflow it can continue in, so nothing new can fail hours later. |
| Target broken by the time of the continuation | The run pauses at the continuation stage; Resume retries | Falls out of the existing pause path. |
| What carries over | Documents folder and the run's prompt | The context did not change; `review.md` and the task text stay reachable. |
| Closing summary | Only the last run asks one | One summary, after the checks are green. |
| Rail | Two titled blocks; the first ends on `watch · continued in watch-pr` and reads finished; header bar and status line switch | Approved from the mockup; no new UI. |
| Starting `watch-pr` by hand | Through the agent (Run Workflow with `pr`) | The composer can pass only a prompt. |
| YAML shape and word | `workflow: { id, args }`; the run "continues in" the workflow | One object like `run`, so `args` can't be written without its workflow. "Handoff" already names the brief a forked session carries, and the stage is this stage's content, not something after it. |
| `in`, `wait`, `milestones`, `reaches`, `new-session` | Deferred, perhaps indefinitely | No user for them. |

Still yours, with my recommendation:

| Decision | Recommendation | Why |
| --- | --- | --- |
| Feedback you gave on the answer that led to the continuation | Carry it to the next workflow's first stage | Dropping what you typed is worse than a few lines of code. |
| Where a continuation stage may sit | Anywhere in the top-level list, not inside a group or a repeated stage | Lets a decision route to it; inside a group it would end the run from the middle of something that expects to finish. |
| `watch-pr`'s closing summary | The default request | It runs in the same conversation, so it can still describe the whole change; started by hand, it describes the watch. |

## Risks

| Risk | Mitigation |
| --- | --- |
| No way back: after the continuation the first run is finished, so Jump can't return to `address` or `implement`. | Accepted. The conversation continues, so you ask the agent directly. |
| `spec-driven` fixes CI failures on the session's model, not `builder`. | Accepted in the interview. A fork can give its own watch workflow a role. |
| A personal or repository `watch-pr` silently changes how both built-ins end. | Intended: it is how a user customises watching. `listWorkflows` shows which file wins. |
| The target is read when the continuation happens, not frozen at the first run's start, so an edit in between applies. | The start-time check catches what exists then; a later break pauses with the error. |
| This stacks on the script library (PR #1399); the watch prompt relies on it. | The pull request says so and merges after it. |
