# Findings

An agent's long turn ends in one long reply: everything it learned arrives at once, as a wall. `pinFinding` gives
the agent a place to put each thing it learns when it learns it, in a form that costs one sentence to read.

## What the user sees

- **A finding** is a card in the conversation, at the place the agent pinned it, marked like a reply's result: an
  accent edge and a Finding label beside its id, the name a reply calls it by. Its title is one sentence and is
  always visible. A finding with evidence carries
  a + on its right edge; the card opens to that evidence
  below the title, at the same type size.
- **Reading findings.** The first finding or correction after a main prompt or steer is highlighted as it arrives.
  While following the agent, the pane holds that finding in view as output arrives. A pending request
  brings the pane back to the latest output. A reader who scrolls elsewhere keeps their place.
  The composer keeps keyboard focus. In the agent pane, Alt+Shift+Down and Alt+Shift+Up move through
  the main transcript's findings in order, stopping at the first and last. Each move closes the finding you leave
  and opens the selected finding's evidence. Alt+Shift+Enter toggles that evidence.
  With two or more, each main finding's card carries a grey ‹ › pair, Previous and Next, that steps from
  that card, faded at the first and last finding. They and the card's evidence button show the
  effective shortcuts on hover. Pressing or focusing a card selects it, as does following a finding mention.
- **Evidence** is, in this order: a call path, a chart, a table, then the agent's markdown.
- **A call path** is the code that runs, as numbered frames in the order it runs. A frame shows what runs there
  (its token), one sentence, its file and line, and a flag on the frame the finding turns on. The picked frame
  opens to the lines around it, its own line lit and its token marked, under its path, which opens the file at
  that line. The flagged frame starts picked; the arrow keys step through the frames, and a press on the picked
  frame closes it, leaving none open. A **More lines** band above and below the excerpt loads the next 20 lines
  of the file on that side.
- **The reply** follows the cards and does not repeat them.
- **A correction** is the same id pinned again, with one sentence on what changed. The card changes in place and
  reads "Updated" until the user's next prompt. Where the agent pinned again, a row shows the
  id and that sentence. Pressing it expands the latest title and evidence in that row. Each row opens and
  closes independently.
- **A comment** steers from a finding. The button on the card's edge (*Comment on Finding*,
  `weavie.agent.commentFinding`, unbound, targeting the highlighted main finding or the BTW finding last pressed or focused) opens the
  [comment box](acp-rich-content/design.md) on the whole finding; highlighting words in its evidence offers the
  selection toolbar. Send makes the comment its own prompt and Add to context attaches it to the next one. The
  agent reads `Finding "<title>" (<id>)`, over the highlighted words when there are any. The card stays mounted
  while its comment is being written. In a BTW, the finding uses that conversation’s reply box. A comment sent
  during a turn steers it when the provider supports steering, or waits in the queue. If the BTW closes, an
  open comment stays available to copy. A comment refused after closure appears with the reason in the BTW.
- **A mention** is a finding's id written in emphasis or as code, in the primary conversation's replies or its
  walkthrough. It reads as a link: hovering or focusing it says what the finding found, and pressing it shows the
  finding's card in the pane, opened, bringing the pane forward when another is fullscreen.

A pin is never drawn as a tool call.

## What the agent is told

Weavie describes the tool and adds the user's own ask to their prompt; it never tells an agent how to write
through a system prompt.

- **The tool.** `pinFinding(id, title, detail?, change?, path?, chart?, table?)` is listed with the block tools, to a
  conversation that can show
  them. Its result names the finding and tells the agent not to restate it in its reply. Nothing
  limits a finding's length. `chart` and `table` take what `showBlock` takes. A pin of an id already pinned is
  refused without `change`.
- **Frames.** The agent sends where each frame is (`path`, `line`, `token`, `text`, `flag?`), never code. Weavie
  reads the file, refuses a frame whose line does not hold its token with the real line and the nearby lines
  that do hold it, and keeps the lines around each frame, and the file's line count, in the finding.
- **The ask.** With `agent.pinFindings` on (the default), each prompt ends with
  "Pin what you find as you go. I read the pins, so don't repeat a pin in your reply; refer to it." Without it
  agents do not call the tool.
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
the claim token on the tool's result, latest-state storage, the `block` push, history, Rewind and `/clear`.

```mermaid
sequenceDiagram
    participant A as Agent
    participant M as McpServer
    participant C as AcpConversation
    participant P as Web pane
    A->>M: pinFinding(id, title, detail)
    M-->>A: token + "Finding 'id' is pinned… don't restate…"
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
  `findingUpdate` row, which names the finding and holds the change but is not a block row: the turn that pinned
  again owns it, and the finding lives while its first row does. A `pinFinding` row is never drawn while in flight.
- **Prompt.** `AgentPromptPreferences.Compose` returns the enabled sentences and `BuildPrompt` adds them.
- **Mentions.** Under a `FindingMentions` provider, which only the primary conversation's prose has,
  `AgentMarkdown` turns an `em` or `code` whose text is a finding id (`AgentPaneModel.findings`) into a button, and
  back when the finding leaves, without rendering the prose again. Pressing it runs `weavie.agent.showFinding`, which
  shows the pane, opens the card and asks for its row once through the session’s finding navigation.
- **Web.** A `finding` row is a transcript entry like any block's. `AgentFindingEntry` draws its card from the
  block's latest state alone, never the row's first title. Its mark comes from the `findingUpdate` rows of
  its conversation since the user last spoke (`AgentPaneModel.findingUpdated`), so no block records a turn. The
  block store holds whether each row's card is open and the frame picked in its call path.

A subagent's pin is discarded with a notice, as its blocks are.

`readSession` gives a finding as the agent's words, its title, call path and detail from the latest state, since a
reply that
does not repeat its findings says little without them. A correction reads as `Finding '<id>' updated: <change>` at
its turn.

## Limits

- A correction made in a turn that is then refused or rewound stays, as with `updateBlock`: that turn's row and
  the card's mark go, and the finding keeps what the correction pinned.
- Two pins of a new id sent in one batch are both checked as first pins, whose `change` is dropped. The one that
  lands second is not applied, with a notice, though its result told the agent it was pinned.
- A correction row shows its change sentence while its conversation's finding is loading.
- A message from another session does not clear the mark; the user's own prompt or steer does, and so does a
  prompt Weavie sends as theirs, such as a workflow's next stage.
- The tool-argument size cap of the block tools applies to a pin; nothing else limits a finding's title or detail.
- A call path has 2 to 20 frames. Its title and each frame's token, text and flag hold at most 2,000 characters, a
  frame's excerpt at most 8,000, and a cited file at most 2 MiB.
- A correction's call path and table start from their own picked frame, sort and filters.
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
