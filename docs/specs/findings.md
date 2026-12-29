# Findings

An agent's long turn ends in one long reply: everything it learned arrives at once, as a wall. `pinFinding` gives
the agent a place to put each thing it learns when it learns it, in a form that costs one sentence to read.

## What the user sees

- **A findings card** holds one exchange's findings, at the place its first was pinned, marked like a reply's result:
  an accent edge and a Finding label beside the shown finding's id. It shows one finding at a time. With two or
  more, the label line reads "n of m", and a dot per finding sits with the card's buttons: the shown one in the
  accent colour, one never shown marked new, and the first finding after each steer ringed. ‹ and › step through
  them, faded at the first and last; pressing a dot shows its finding. The dots, arrows, Play and Comment
  share the label row. The title wraps across the card below it. The card is always open.
- **An exchange** starts with a prompt or a submitted answer to a question form, including during a workflow
  stage. Pins made while the question is pending still belong to the current exchange. Steers and messages from
  other sessions keep their existing card. Each side conversation groups its own findings.
- **Reading while the agent works.** A finding that arrives adds a dot and changes nothing else: the shown finding,
  the card's size and the scroll position stay. A new exchange’s card is highlighted as it arrives and,
  while following the agent, held in view as output arrives. A pending request brings the pane back to the latest
  output. A reader who scrolls elsewhere keeps their place. Switching findings at the bottom keeps the pane there.
  Above the bottom, switching findings keeps the card's top in place. Opening a point also holds the card's top.
  Each card remembers the finding it last showed.
- **A finding** reads, each part only when it has one: its plain spoken sentences; its points; a call path; a
  chart; a table; the agent's markdown.
- **A point** is a row: its mark (unverified, gap or fix), its head in emphasis, and under it the first lines of
  its text, dimmed (`agent.findings.previewLines`, 1 by default; 0 shows the head alone). Pressing a row opens it
  in place to the whole text as the agent wrote it, its place (linked: a `path:line` opens the file there) and its
  own points, nested up to three levels. Opening a point collapses the other points in that finding by default.
  Turn off `agent.findings.collapseOtherPoints` to keep several open. Pressing an open point closes it. Point text
  renders inline Markdown in both states. Following a link leaves the point open or closed as it was. Raw HTML
  appears as text.
- **A call path** is the code that runs, as numbered frames in the order it runs. A frame shows what runs there
  (its token), one sentence, its file and line, and a flag on the frame the finding turns on. The picked frame
  opens to the lines around it, its own line lit and its token marked, under its path, which opens the file at
  that line. The flagged frame starts picked; the arrow keys step through the frames, and a press on the picked
  frame closes it, leaving none open. A **More lines** band above and below the excerpt loads the next 20 lines
  of the file on that side.
- **Keys.** Alt+F (Focus Finding) moves keyboard focus into the current card; pressing a card focuses it too.
  While a card has focus, Left and Right step its findings, Up and Down move through its point rows, Enter opens
  a row and Space plays the card, from a point row too (on any other button inside the card, Space presses the
  button). Ctrl+1 returns to the prompt box with its draft intact, and Escape keeps its
  meaning. The current card is the one last pressed, focused or stepped, else the latest. Previous and Next
  Finding have no binding outside a focused card. Every button's tooltip shows the binding in force.
- **Touch.** A one-finger sideways swipe on a card steps its findings: leftward to the next, rightward to the
  previous. The card's title and body follow the finger with the neighbouring finding beside them, and on
  release slide the rest of the way, the card taking the new finding's height as it lands, or back when the
  finger travelled under 48px. The card keeps its height while the finger is down, and its label row, dots and
  buttons stay where they are. At the first or last finding the content gives a third of the travel and springs
  back. With motion reduced the release does not slide. A drag that sets off vertically scrolls the pane, as
  does a touch that lands while the pane is still coasting. A swipe that starts in a table or a chart, in any
  other part that scrolls sideways, in a text field, or in the strip at either screen edge the browser navigates
  history from, is left to that owner. Weavie's own back swipe does not start on a card. The card shows the new
  finding from the moment the finger lifts; the slide only draws it arriving, so anything pressed during the
  slide acts on the finding already shown. ‹ ›, the dots and the keys step at once. A swipe cannot begin until
  the slide before it has ended.
- **Play** shows a finding, or a main-conversation reply labelled Results, one word at a time, in a band laid over
  the card's head (over the top of the reply for Results). The word sits at the card's centre, large, its fixation
  letter in the accent colour between two fixed marks; the rest of the card dims and nothing in the pane moves.
  The pace is `agent.playback.wordsPerMinute` (600 by default); the first words run slower, a long word or a
  clause's last word holds longer, and a sentence ends in a blank beat. Space pauses and resumes, stepping back
  three words; any other key, or a press anywhere, stops it and does nothing else, so a swipe that stops it
  steps nothing; hiding the page pauses it.
  A finding plays its title and its plain sentences, or else each point's head and text and its detail's prose;
  Results and a detail play without tables or code; Play Results (`weavie.agent.playResults`, unbound) plays the
  latest one. A card that leaves the page stops its stream. A side conversation at rest has Play on the right of
  its Reply row, in its card and its tab: it plays the conversation's latest reply in a band over that row, and
  Play Results plays it while its open card is the one last pressed or focused and shows Play, and the main
  Results otherwise.
- **The plain-language tip.** Playing a finding that has no plain sentences offers, once,
  `agent.findings.plainLanguage`; Turn on sets it for sessions started after.
- **The reply** follows the cards and does not repeat them.
- **A correction** is the same id pinned again, with one sentence on what changed. Pinned in a later exchange, it is a
  finding of that exchange's card, showing its change sentence over the finding's latest state; the card that holds the
  original changes in place and reads "Updated" until the user's next prompt. Pinned again in its own exchange, the
  finding changes in place and reads "Updated" too.
- **A comment** steers from a finding. The button on the card's edge (*Comment on Finding*,
  `weavie.agent.commentFinding`, unbound, targeting the current main card or the side conversation's card last
  pressed or focused) opens the [comment box](acp-rich-content/design.md) on the shown finding; highlighting words in
  it offers the selection toolbar. Send makes the comment its own prompt and Add to context attaches it to the
  next one. The agent reads `Finding "<title>" (<id>)`, over the highlighted words when there are any. A comment
  sent during a turn steers it when the provider supports steering, or waits in the queue. If a side conversation
  closes, an open comment stays available to copy.
- **Quick peek.** An exact finding ID in inline code or emphasis in a primary reply or walkthrough opens a
  reader level with that citation and right beside the click, or beside the part of it in view when a key opened it:
  on the side with more room, or above or below when neither side has enough. Scrolling a table sideways leaves it
  where it is, clear of the mouse. It opens 48em of the reading font wide; there, dragging its free edge, or Resize Quick
  Peek and the arrow keys, sets a width this device keeps for every later peek, within the room available. Above or
  below it has no drag edge. The transcript keeps its place. Escape or Close returns focus to the citation. Its evidence takes keyboard focus on open and after Read correction. Escape closes an open table filter before it closes Quick peek.
  Authored links, code blocks and longer literal examples retain their Markdown meaning. Points start collapsed.
  In Quick peek and Activity, collapsed points use the same preview setting as the conversation card.
- **Finding activity.** The Findings button opens a session-owned editor tab with a searchable, newest-first
  history. Open in Activity selects the cited finding. Each correction has a change note, its recorded headline
  and the previous headline when available. Points start expanded. Each reader keeps its own point selections.
  New arrivals appear as unread and leave the selected revision in place. Superseded revisions carry a historical
  label even when the newer event is outside the search. Returning to the tab restores its search and reading
  position. After a page reload, a restored Activity tab opens the newest revision once history loads, without
  moving keyboard focus. An explicit jump to a revision outside the search clears the filter and focuses that revision.
  Read correction opens the newer evidence.
- **View in conversation** opens the original card’s folded workflow stage or side tab and gives the card keyboard focus.


A pin is never drawn as a tool call. Why the card looks this way, and what was measured on the way, is in
[finding-cards/design.md](finding-cards/design.md).

## What the agent is told

Weavie describes the tool and adds the user's own ask to their prompt; it never tells an agent how to write
through a system prompt.

- **The tool.** `pinFinding(id, title, points?, detail?, change?, path?, chart?, table?)` is listed with the block
  tools, to a conversation that can show them. A point is `{head, text, where?, mark?, points?}`: up to 20 a level
  and three levels, `mark` one of unverified, gap, fix. With `agent.findings.plainLanguage` on (off by default) the
  tool also lists `say`, the finding in plain spoken sentences, and requires it; the setting applies to sessions
  started after, since an agent learns its tools when it starts. Both pin and repin confirmations give the exact ID in backticks to copy into a reply. Nothing limits a finding's text, its points' text or `say`. `chart` and `table`
  take what `showBlock` takes. A pin of an id already pinned is refused without `change`.
- **Frames.** The agent sends where each frame is (`path`, `line`, `token`, `text`, `flag?`), never code. Weavie
  reads the file, refuses a frame whose line does not hold its token with the real line and the nearby lines
  that do hold it, and keeps the lines around each frame, and the file's line count, in the finding.
- **The ask.** With `agent.pinFindings` on (the default), each prompt ends with
  with a request to pin findings as they arise and cite the exact ID in backticks wherever a reply refers to one.
  A title takes its citation beside it, including in lists, bold text and Markdown tables.
- **Visuals.** With `agent.preferVisuals` on (the default), each prompt also ends with "In your replies to me, I
  prefer diagrams and tables to paragraphs of text where they fit." It names replies so that a commit message
  or a PR body stays text. What the pane draws is in [agent guidance](acp-rich-content/design.md#agent-guidance).
- **The reader.** With `agent.adhdReader` on (off by default), each prompt also ends with "I have ADHD. I lose
  the thread in long paragraphs and dense wording, so keep what you write to me brief and plain. Brief is about
  the words: do the work as thoroughly as you otherwise would, and still tell me the caveats and gaps." The
  second sentence is there because without it agents did less work and dropped caveats.
- **The walkthrough.** With `agent.walkthrough.beforeEditing` on, the primary conversation's prompts also ask for a
  [walkthrough](code-walkthroughs/design.md#the-ask) before editing, and, with pins on too, say that pins are
  conclusions and the walkthrough explains the code.

The sentences are one extra text block after the user's text, in the user's voice, with a blank line on each
side because an agent reads a prompt's text blocks as one run. The block ends with "Weavie adds this paragraph
from my settings to every prompt, so there is nothing here to remember." Without it Claude saved the asks to the
user's memory as a preference they had just stated. The transcript, prompt history, Rewind and
`readSession` show only what the user typed.

| Prompt | Pin ask | Visuals, reader |
|---|---|---|
| Composer prompt, steer, bundled prompt, review hints, a workflow stage on the main conversation | yes | yes |
| `/btw` side conversation or a workflow stage on its own conversation | no | yes |
| A message from another session | no | no |
| A provider slash command, or any typed prompt that begins with `/`: Claude runs a slash command itself only when it is the last text block | no | no |
| Terminal Claude, consultations, ad-hoc inference | no | no |

## How it works

A finding is a third kind of [agent block](acp-rich-content/design.md), so it inherits the block machinery:
the claim token on the tool's result, the `block` push, history, Rewind and `/clear`. Each accepted pin also captures an immutable revision.

```mermaid
sequenceDiagram
    participant A as Agent
    participant M as McpServer
    participant C as AcpConversation
    participant P as Web pane
    A->>M: pinFinding(id, title, detail)
    M-->>A: token + "Finding 'id' is pinned… cite its exact ID…"
    A-->>C: tool row carrying the result
    C->>C: claim the token: first pin or re-pin?
    C-->>P: first pin: a block row of category "finding", and the block
    C-->>P: re-pin: a row of type "findingUpdate" holding the change, and the block's new state
    P->>P: the row draws the card from the block's latest state
```

- **Core.** `AgentBlock.Finding` holds the detail, call path, chart and table, and the block's title is the finding.
  A frame is checked through the [walkthrough's file reads](code-walkthroughs/design.md) and holds its own
  excerpt (`From`, `Code`: four lines each side), so the card draws without asking the host for the file.
  `AgentBlockRules.Pin`
  validates a pin and `Apply` replaces a finding with its next pin, stamping `UpdatedAtMs`. A finding and a chart
  or table never share an id, and `updateBlock` refuses a finding.
- **Claim.** The first pin of an id turns its tool row into the block row. A later pin turns its row into a
  `findingUpdate` row, which names the finding and holds the change but is not a block row: the exchange that pinned
  again owns it, and the finding lives while its first row does. A `pinFinding` row is never drawn while in flight.
- **Prompt.** `AgentPromptPreferences.Compose` returns the enabled sentences and `BuildPrompt` adds them.
- **Mentions.** Under a `FindingMentions` provider, which only the primary conversation's prose has,
  `AgentMarkdown` turns an `em` or `code` whose text is a finding id (`AgentPaneModel.findings`) into a button, and
  back when the finding leaves, without rendering the prose again. The button opens Quick peek. View in conversation
  uses `weavie.agent.showFinding` to reveal the card.
- **Revisions.** The host commits each accepted pin's rich block, revision key and transcript event in one transaction.
  The session's `findingRevision` request reads the recorded body on demand. The feed reads the pin events before
  transcript grouping, including multiple corrections in one exchange. Older events can carry a headline or a
  change note with no historical body. An older journal can retain a block after a rewind discards its correction.
  The upgrade preserves recorded headlines and attaches a consistent original block or a correction whose
  update and completion timestamps match. Activity lists plausible evidence of uncertain origin separately as
  **Saved evidence · revision unknown**. It has no change note or position in the revision history. The surviving
  event reports its evidence as unavailable. Rewinding past that event removes the separate copy too.
- **Web.** `AgentPaneBlocks` folds an exchange's `finding` rows and its `findingUpdate` rows for earlier exchanges' findings
  into one `findings` entry at the first one's place, so the virtualized transcript sees one ordinary row per exchange.
  `AgentFindingsCard` draws the shown finding from its block's latest state through `AgentFindingBody` and
  `AgentFindingPoints`. Its Updated mark comes from correction rows since the last prompt and findings pinned
  again in place (`AgentPaneModel.findingUpdated`). The
  block store holds each card's shown finding, which findings were shown, which point rows are open (per pin), and
  the frame picked in a call path. `finding-navigation` keeps the main transcript's current card;
  `finding-target` gives the finding commands one target per card. `word-stream` holds the timing and
  `word-player` the one stream playing, which takes every key ahead of the bindings while it runs.

- **Swipe.** The card's title row and body are each a track of pages: the shown finding, and beside it during a
  swipe its neighbour. When the finger lifts far enough the card steps at once and keeps the finding it left drawn
  on the other side; the slide then runs each track from where the finger left it to rest, and from the old height
  to the new, and ends by dropping that page. Nothing is owed when the slide ends, so a step from anywhere else
  during it is an ordinary step. `finding-swipe` moves the tracks through a CSS variable, so a drag renders
  nothing. The drag itself is `trackSidewaysDrag` (`src/web/src/mobile/sideways-drag.ts`), the one tracker the
  phone's back swipe and surface bar also use: it takes the points a surface's own events report, waits 12px,
  keeps the side the drag set off toward, and commits past 48px. Its touch adapter hears the rest of a touch on
  the element the touch began on, so a drag outlives that element leaving the page.

A subagent's pin is discarded with a notice, as its blocks are.

```mermaid
flowchart LR
    R[finding and findingUpdate rows] -->|AgentPaneBlocks, per exchange| G[one findings entry]
    G --> C[AgentFindingsCard: the shown finding]
    C --> B[AgentFindingBody: say, points, path, chart, table, detail]
    C --> P[word-player: Play]
    N[finding-navigation: current card] --> C
```

`readSession` gives a finding as the agent's words, its title, plain sentences, points (`- head: text (where)
[mark]`, indented by level), call path and detail from the latest state, since a reply that
does not repeat its findings says little without them. A correction reads as `Finding '<id>' updated: <change>` at
its turn.

## Limits

- Rewinding or retracting a correction restores the surviving revision. An older journal can retain just its title when its later body is discarded.
- Two pins of a new id sent in one batch are both checked as first pins, whose `change` is dropped. The one that
  lands second is not applied, with a notice, though its result told the agent it was pinned.
- A correction shows its change sentence while its conversation's finding is loading.
- Parallel pins are listed in the order the agent reports them, which for some agents is the reverse of the order
  it called them in.
- The plain-language tip waits for a Play in this run of the host; it is not remembered across restarts.
- A message from another session does not clear the mark; the user's own prompt or steer does, and so does a
  prompt Weavie sends as theirs, such as a workflow's next stage.
- The tool-argument size cap of the block tools applies to a pin; nothing else limits a finding's title or detail.
- A call path has 2 to 20 frames. Its title and each frame's token, text and flag hold at most 2,000 characters, a
  frame's excerpt at most 8,000, and a cited file at most 2 MiB.
- A correction's call path, table and open rows start from their own picked frame, sort, filters and rows.
- A frame's excerpt is the file as it stood when pinned. It does not follow later edits; its path opens the file as
  it is now. More lines are read from the file as it is now, and only while it still holds the excerpt at the
  same lines; otherwise nothing loads and an error says the file changed.
- `readSession` leaves out a finding's chart and table, as it does a chart or table block.

## Measurements

Measured with real agent runs on one research task and one fix task (one or two runs per arm, so direction is
firmer than size). The runs used an earlier design: findings listed on a board above the composer, an ask that
named the board, and a tool result that asked the agent to place each finding in its reply as `[[id]]`. The
current wording has not been measured. "Visible words" are what the user must read: titles plus reply.

| Arm, Opus | Visible words | Commands run |
|---|---|---|
| No pins | 853, 1,038 | 47, 39 |
| Pins | 643 | 34 |
| Pins, result reminds the agent not to restate | 561 | 33 |
| Pins and reader sentence | 541 | 40 |

- The tool description alone produced no pins in six runs; the ask produced them in every run.
- A 60-word limit on a finding caused refusals at 61 to 64 words, so there is none.
- The reader sentence without its second sentence cut the commands run to 26 and dropped the gaps from a fix
  report.
- Real titles ran 130 to 195 characters, three or four lines in the pane. A shorter title says too little to skim.
- No run corrected a finding, so replacement and its `change` sentence are untested with real agents.

### Evidence in a pin

Measured before it was built, with real Claude agents and a stand-in tool carrying these fields and descriptions
(two runs per prompt). Nothing was added to the prompt.

| Prompt | Pins carrying a block | What they used |
|---|---|---|
| Research on two issues, 4 runs | 6 of 12 | a call path in every run (5 to 8 frames), 2 tables |
| A data question, 2 runs | 5 of 5 | 2 charts, 3 tables |
| A request for ideas, 2 runs | 0 of 7 | nothing |

- The line check refused 4 frames that pointed one or two lines off; each was right on the next call.
- Without these fields, agents answering the data question drew charts and tables as separate blocks beside the
  pins.
- One run of the shipped tool in the app, on the research and the data prompt: 5 of 5 pins carried a block (a
  6-frame call path, 1 chart, 4 tables), and no frame was refused.
