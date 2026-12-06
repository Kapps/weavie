# Finding cards: tasks

In order. Each is testable alone; the test that proves it is named. Requirement sections refer to
[requirements.md](requirements.md).

## Core

- [x] 1. **Points on the finding model.** Add the point type and `Say`/`Points` to the finding and its
  request; validate depth, count and marks in the pin rules (§6.1). *Proves it:* `AgentBlockTests`: a fourth
  level, an unknown mark and 21 points are refused; detail-only JSON round-trips; `dotnet build
  src/Weavie.Headless` has no AOT warning.
- [x] 2. **Plain-language setting and the two tool schemas.** `agent.findings.plainLanguage`; `tools/list` and
  the pin check both read it (§6.2, §7). *Proves it:* `RegistryMcpTests.Blocks`: `say` listed and required only
  when on; a pin without it refused when on, kept when off.
- [x] 3. **`readSession` text** for `say` and points (§6.5). *Proves it:* `AgentTranscriptTests`.
- [x] 4. **Device settings** `agent.findings.previewLines` and `agent.playback.wordsPerMinute`, carried to the
  page with the other agent display settings (§7). *Proves it:* Core settings tests and the display JSON test.

## Grouping and navigation

- [x] 5. **Group a turn's findings when the conversation is assembled.** One `findings` entry per turn holding
  its members; a prompt closes the group and a steer does not; the first member after a steer is flagged; a
  correction joins the later turn; each `/btw` groups its own (§1.1–1.2, §1.5, §1.10, §2). *Proves it:* `AgentPaneBlocks.test.ts`.
- [x] 6. **Navigation by group.** Step within the current card, remember the last member shown per card, mark
  members never shown, show a finding by id for mentions (§1.5–1.9). *Proves it:* new
  `finding-navigation.test.ts`.

## The card

- [x] 7. **Card, body and point rows.** Split the finding entry into the group card, the body and the points;
  open rows and the shown member live in the block store; agent text only as text (§1.3–1.6, §3). *Proves it:*
  `e2e/functional/agent-findings.spec.ts`, rewritten: dots, the steer mark, `n of m`, rows open and close, `where` opens the
  file, markup in point text shows literally, a detail-only finding draws.
- [x] 8. **Commands, focus and keys.** `focusFinding` and `playFinding`; the card-focused context; `Alt+F`,
  and Left/Right/Space in a focused card; remove Toggle Finding Evidence and the `Alt+Shift` bindings; `Ctrl+1`
  from a card lands in the prompt box (§4). *Proves it:* the same spec: the §4 acceptance walk; tooltips follow
  a rebind; arrow keys in a call path step frames.
- [x] 9. **Scrolling.** Record the reader's place before a member swap or row open; an arriving member moves
  nothing (§1.7–1.8). *Proves it:* `e2e/agent-finding-scroll.spec.ts`: an arrival leaves the card's box and the
  scroll offset unchanged; a swap to a taller member keeps the card's top.

## Play

- [x] 10. **Word timing as a pure module.** Words, the fixation letter, per-word hold (§5.4). *Proves it:*
  `word-stream.test.ts` with fake timers.
- [x] 11. **The player and its buttons.** One owner for play, pause and stop; the band over the header; key and
  press capture while playing; Play on finding cards and on Results; what each plays (§5). *Proves it:* e2e: bounding boxes of the card and its neighbours identical before, during and after;
  `Space` pauses; another key stops and types nothing; Results skips a table and a code block.
- [x] 12. **The tip.** A signal from the page when Play starts without `say`; the suggestion and its Turn on
  command (§8). *Proves it:* a `SuggestionService` test, and one e2e: Play with the setting off shows the card
  and Turn on sets the setting.

## Finish

- [x] 13. **Budgets, phone and docs.** Rewrite the agent-pane render budget spec's finding step and run
  `e2e:perf`; a tap pass in the mobile spec (§9); rewrite `docs/specs/findings.md` to the new behaviour and
  the AGENTS.md concept line if it changes.
- [x] 14. **The tool-shape check** with real Claude and Codex, reported in the PR (§10).
  *Result:* with the first wording ("points are separate things to know") Claude folded separate findings into
  points on the catch-up question: 6.8 findings a run against the old tool's 9.3 on the same day, with four key
  findings carried nowhere. A wording that said what points are for (what stands behind the title) and that a point
  shows as a few words until opened brought it back: with it Claude pins 10.0 a run and one finding of 56 is carried nowhere,
  Codex is unchanged (8.5 against 7.5), and Claude loses nothing on the numbers and code questions. The catch-up
  question is date-bound ("two weeks") and one arm's runs spread from 3 to 11 findings, so its arms are compared
  over six to eight runs each, made on one day. The shipped tool keeps that last sentence and calls points the rest of what there is to know
  about the finding, which was not run again. On three implementation questions (#1324, #1308, #1292) no wording, and
  no finding tool at all, changed how many of the merged change's details the agents left out. The title is described as
  what the user takes away before opening any row and a point's head as stating the point, which on a design question
  (two runs each) gave Claude shorter titles and heads that say the point; Codex's heads stayed labels.
