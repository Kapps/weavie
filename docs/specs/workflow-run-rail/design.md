# Workflow run rail: design

## Goal

While a workflow runs, the agent pane should answer four questions without scrolling through a log:

| Moment | Question | Answered by |
| --- | --- | --- |
| Glance | Is it moving? Does it need me? | a block bar in the pane header |
| Check-in | What happened while I was away? | one row per finished stage, with its outcome |
| End | What changed, and what do I do now? | a closing summary |
| Step in | What did the reviewer say? | opening that stage's row |

Today one chronological conversation serves all four. About half of it is Weavie talking to the agent (stage prompts,
stage reports, stage cards), at the same weight as the agent's replies to the user.

## Why this approach

A finished stage folds into one row on a rail in the conversation. A stage that shows its rows, the current one
and a finished one the reader opened, heads a frame around them, so where each stage's output starts and ends is
drawn and not read.

```mermaid
flowchart TB
  P["your prompt"] --> T["basic-task · running"]
  T --> C["change · outcome · 10m"]
  C --> G["reviewed · round 2"]
  G --> R["review · reviewer · outcome"]
  R --> A["address · current stage, open"]
```

- **Outcomes already exist.** Every stage ends by giving `completeStage` a short summary. The row shows its first line,
  so the agent writes nothing new.
- **The conversation stays one scroll.** There is no second view and no mode to be in.
- **The stage list is the conversation.** A separate graph or list above the conversation repeats what the conversation
  already holds in order.

## Alternatives rejected

| Alternative | Why not |
| --- | --- |
| A docked graph of the workflow (thirteen layouts tried) | A general graph does not fit the pane's width, and every version repeated the conversation below it. |
| A ledger opened from the header | Outcomes one click away, the summary still below all the work, and it looked clunky while a run was in progress. |
| One stage on screen at a time | Hides outcomes until clicked and makes it unclear where typing goes while reading an old stage. |
| Each stage as one card holding its conversation | Rewind, finding navigation and skipping off-screen rows work on main's rows only, so the stage the user works in would lose them. The frame gives the same look over ordinary rows. |
| Several finished stages open at once | Two open stages put the current one two screens further down and showed the same finding card twice. |
| Indenting an open stage's rows | A finding card already has two nested lines; a third appeared in finished stages only. |
| A colour per stage | Green, blue, amber and red already mean done, working, needs you and failed. |
| The full summary as the open stage's headline | It is the agent's note to the model that picks the next stage, a third telling after the findings and the reply. |
| Keeping each stage's closing reply visible | Real closing replies are over a screen tall, so a check-in still means scrolling. |
| The summary as a stage in each built-in workflow | Every workflow ends on rows and needs a closing answer, so it is a workflow field that is on by default. |
| Never folding the user's own messages | A stage that is mostly a conversation (interview, plan) would never fold. |
| Stamping each row with the engine's current stage | The engine moves on when `completeStage` is called, mid-turn, so a stage's closing words would belong to the next stage. |

## Decisions that are yours

Each has my recommendation. Requirements are written to the recommendation.

| # | Decision | Recommendation | Why |
| --- | --- | --- | --- |
| 1 | A run started from the new-session composer has its prompt only inside the first stage prompt, which is now hidden. Show it? | Yes: the run's title row is preceded by your prompt, as an ordinary prompt row. | Without it the rail has no cause above it. |
| 2 | Findings pinned during a stage: fold with the stage, or stay visible? | Fold with the stage, and mark the row `3 findings`. A BTW card folds with the stage it was asked in. | A real run pinned a finding in most stages; leaving them out keeps the clutter. A BTW card between two rail rows split the rail, and the chip above the composer still reaches it. |
| 3 | When is a block amber? | Whenever the run cannot continue without you: a question for you, or a stage waiting on your reply. Red for failed, paused and stalled. In the transcript a decision waiting on you keeps the green frame of any open step and reads `needs you`. | Amber should mean exactly "your turn"; a question reads like every other step. |
| 4 | What is a block? | One per stage that does work. A group contributes its stages, not a block of its own. A task list shows one sub-block per task once the list is known. | Matches the mocks; a group block would hide the review loop's progress. |
| 5 | The header after a run finishes | The bar stays, all green, labelled `done`, until another run starts in the session. | The blocks remain the way to jump to a stage's row. |
| 6 | Clicking a block needs a command under the repository's rules, and stage navigation commands are out of scope | One command, not listed in the palette and unbound, used only by the click. | Keeps the rule without adding palette entries. |
| 7 | `summary: true` in a workflow file | Accept it as "use the default". | It is what someone will type. |
| 8 | Which values a custom `summary` prompt may reference | `run.*` and `inputs.*` only, not stage outputs. | A stage may have been skipped, and a finishing run cannot pause on a missing value. The summary turn runs in the session's conversation, which already holds every stage's result. |
| 9 | Jumping a run straight to done | It still sends the summary. | The run finished. |
| 10 | Default summary prompt | "Summarise this run for the user: what changed and what a user now sees or does differently, what review found and anything left open, and links to what the run produced." | Covers both built-in workflows without naming their stages. |
| 11 | Replying inside a running stage's card goes away with the card | Accept. The composer talks to the session's conversation; approvals a stage asks for still show under its row. | One place to type. |

## Risks

| Risk | Effect | Handling |
| --- | --- | --- |
| The engine keeps no history and has no clock | The rail's data does not exist yet; this is the largest part of the work. | A visit log on the run, written at each stage transition, with a clock supplied to the engine. |
| Folding inside a virtualized, bottom-anchored list | A fold could move what the reader is looking at. | Folds are applied unless the reader scrolled up, who keeps stages open until they return; a reply the pane holds at its start line folds with its stage. Covered by a scroll test and the render budget tests. |
| Rewind | Rewinding the conversation past a stage does not rewind the run, so rows could reappear or disagree. | A task establishes what Rewind does to a live run today before the rail's behavior there is fixed. |
| Long loops | Every pass and every task is a row; nothing bounds a fifty-task list. | Finished groups and task lists collapse to one row. Measured on a fifty-task run of a thousand rows: the pane loads its history in under 3 ms and takes a live update in about 2 ms with the rail or without it. |
| Runs in flight when this ships | They load with no visit log, so finished stages have no rows. | Accepted: no conversion code. The current stage gains its row at the next transition. |
| Stage prompts carry the agent's reader preferences only for user turns today | Marking stage turns as workflow-made would silently drop them. | The same change admits workflow turns; a test asserts it. |
| Existing workflow e2e specs assert the old header text and stage cards | Seven specs fail until rewritten. | They are rewritten in the same change. |
| This reverses three stated rules | `workflows.md` says a workflow must not take over the session, and the header brief rules out a stage count and a run view. | Both documents are rewritten; the brief is marked superseded. |
