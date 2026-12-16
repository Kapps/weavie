# Finding cards: requirements

Behaviours and acceptance criteria for the build. The why is in [design.md](design.md).

Everything a user can do has a mouse path and a keyboard path. Raw HTML in agent text appears literally.

## 1. One card per turn

1. A turn's finding rows and correction rows draw as one card, at the place of the first one. The other rows of
   the group draw nothing.
2. A group ends at the user's next prompt. A steer does not end it, and neither does a message from another
   session.
3. The card is always open. It shows one member at a time.
4. The label line reads `Finding`, the shown finding's id, `n of m`, and one dot per member. `n of m` and the
   dots are absent when the group has one member.
5. A dot is a button named for its finding. Pressing it shows that member. The shown member's dot is marked
   current; a member never shown is marked new. The first member pinned after each steer carries a steer mark
   in its own colour, which stays whatever else the dot shows, and its name says it follows a steer.
6. ‹ and › sit with the card's other buttons, are absent for a single member, and are disabled at the first and
   last member with the tooltips `First finding` and `Last finding`.
7. A member that arrives while the card is on screen adds a dot and changes nothing else: the shown member, the
   card's height and the scroll position are unchanged.
8. The first card after a prompt is highlighted and held in view while following, as the first finding is
   today.
9. Each card remembers the member it last showed for as long as the session's page lives.
10. A `/btw` side conversation groups its own findings by its own turns, with the same card.

**Accept:** a turn with three pins shows one card reading `1 of 3`; ›, the third dot, and `→` in the focused card
each change what is shown; a fourth pin arriving adds a dot and the card's bounding box does not change; a
steer followed by a pin adds a dot with the steer mark to the same card.

## 2. Corrections

1. A pin of an id already pinned in an earlier turn adds a correction member to the current turn's card. That
   member shows the change sentence above the finding's latest state.
2. The card that holds the original pin shows the latest state and reads `Updated` until the user's next prompt,
   as today.
3. A pin of an id already pinned in the same turn updates that member in place and adds no member.

**Accept:** a correction in turn 2 of a finding from turn 1 gives turn 2's card a member with the change
sentence, and turn 1's card reads `Updated`.

## 3. Card body

In this order, each part only when the finding has it: the plain-language text (`say`) as paragraphs; the
points; the call path; the chart; the table; the markdown detail. A finding with only a title and detail draws
as title and detail.

### Points

1. A point is a row: its mark (`unverified`, `gap` or `fix`) if any, its head in emphasis, and under the head
   its first N lines of text, dimmed and ending in an ellipsis if clipped. N is `agent.findings.previewLines`.
2. Pressing a row opens it in place: the full text as the agent wrote it, in one block, quieter than the head;
   the point's `where` on its own line, linked the way file references in replies are; then its sub-points.
3. Pressing an open row closes it. Opening a row collapses the others in the finding by default. With
   `agent.findings.collapseOtherPoints` off, any number of rows can be open.
4. A sub-point shows its head and full text, and its own sub-points, to three levels.
5. Which rows are open is remembered per finding state, so a correction starts with its rows closed.
6. With N = 0 a closed row is its head only.
7. Point text renders inline Markdown in both states. Images show their alt text. Tab reaches visible links in
   the preview and all links in an open point. Activating a link preserves the row’s expansion state.

**Accept:** a point whose text contains `<b>` and `{{x}}` shows those characters literally, closed and open; a
row with a `where` of `src/a.ts:10` opens that file at line 10 when pressed; with the setting at 2 the preview
is two lines.

## 4. Keys

| Where focus is | Key | Does | Command |
|---|---|---|---|
| Agent pane, findings exist | `Alt+F` | Focus the current card | `weavie.agent.focusFinding` (new) |
| A finding card | `Left` / `Right` | Previous / next member | `weavie.agent.previousFinding` / `nextFinding` |
| A finding card | `Up` / `Down` | Move through the point rows | none: local to the rows |
| A finding card | `Tab` / `Shift+Tab` | Move through rows and buttons | none: native |
| A point row | `Enter` | Open or close the row | none: native |
| A finding card | `Space` | Play the shown member | `weavie.agent.playFinding` (new) |
| Anywhere | `Ctrl+1` | Focus the agent pane's prompt box | `weavie.pane.focusByIndex` (existing) |

1. The current card is the one last pressed, focused or stepped; otherwise the latest turn's.
2. The bindings are the same on every platform. `Alt+Shift+Up`, `Alt+Shift+Down` and
   `weavie.agent.toggleFinding` (`Alt+Shift+Enter`) are removed. Previous and Next Finding have no binding
   outside a focused card; they stay in the palette and can be bound.
3. From a focused card, `Ctrl+1` puts the caret in the prompt box with its draft intact.
4. `Esc` keeps its meaning in the agent pane, including in a focused card.
5. Inside a call path, the arrow keys step frames and do not change the member.
6. Pressing a card focuses it. Nothing else moves focus out of the prompt box.
7. Every button's tooltip shows the binding from the command catalog, and follows a rebind.
8. In a `/btw`, the commands act on the card that has focus there.

**Accept:** from the prompt box, `Alt+F` then `→`, `↓`, `Enter`, `Ctrl+1` steps a member, moves to a row, opens
it, and leaves the caret in the prompt box with its draft intact.

## 5. Play

1. Every finding card, in the main conversation and in a `/btw`, has a Play button with the card's buttons.
   Every reply labelled `Results` has one beside the label. A `/btw`'s replies have none.
2. Playing shows one word at a time in a band laid over the card's header (for Results, over the top of its
   text), centred on the card, large and in emphasis weight. One letter of each word, chosen by word length, is
   in the accent colour and always at the same place; fixed marks sit above and below it.
3. The rest of the card dims once when playing starts. From start to end, no element of the pane changes size
   or position.
4. Pace: `agent.playback.wordsPerMinute`. The first four words run slower; a long word and a word ending in a
   comma, semicolon or colon hold longer; an empty beat follows a sentence.
5. `Space` pauses and resumes, stepping back three words on pause. Any other key, a press anywhere, or the end
   of the text stops, and the card is as it was. The key or press that stops does nothing else.
6. Starting Play on one card stops any other. Playing pauses when the page is hidden.
7. What plays: for a finding, the title and then `say`; with no `say`, the title and then each point's head and
   text, depth first, without `where`. For Results, its prose with tables, code blocks and inline code removed.
8. The band is hidden from screen readers. With reduced motion, the dim does not animate.

**Accept:** the bounding boxes of the card and of the rows before and after it are identical before, during
and after playing; `Space` pauses and resumes; `x` stops and types nothing in the composer.

## 6. The tool

1. `pinFinding` accepts `points`: a list of `{head, text, where?, mark?, points?}`, nested to three levels, at
   most 20 per level. `head` and `where` are limited like other block text; `text` is not limited. `mark` is one
   of `unverified`, `gap`, `fix`. A pin outside these limits is refused, naming what is wrong.
2. With `agent.findings.plainLanguage` on, the tool also lists `say` and requires it; a pin without it is
   refused, naming the field. With the setting off the tool does not list `say`; one sent anyway is kept.
3. `path`, `chart`, `table`, `detail` and `change` are unchanged.
4. Only the tool's and fields' descriptions change. No sentence is added to prompts.
5. `readSession` gives a finding as its title, `say`, its points as an indented list (`head: text (where)
   [mark]`), its call path and its detail.

**Accept:** `tools/list` shows `say` as required only with the setting on; a pin with a fourth level of points,
an unknown mark, or 21 points at one level is refused.

## 7. Settings

| Key | Owner | Default | Range | Applies |
|---|---|---|---|---|
| `agent.findings.previewLines` | device | 1 | 0–3 | at once |
| `agent.findings.collapseOtherPoints` | device | on | on/off | next point opened |
| `agent.playback.wordsPerMinute` | device | 600 | 200–1000 | next Play |
| `agent.findings.plainLanguage` | machine | off | on/off | new sessions |

## 8. The tip

When Play starts on a finding that has no `say` and `agent.findings.plainLanguage` is off, a suggestion card
offers to turn the setting on. Acting on it sets the setting and says it applies to new sessions. Dismissing it
is remembered like any suggestion.

## 9. Phone

The same card. Tapping a row, a dot, a chevron or Play does what a press does; a tap anywhere stops playing.
A sideways swipe steps the findings ([Touch](../findings.md#what-the-user-sees)).

## 10. The tool-shape check

Before the PR is ready: real Claude and real Codex answer the same three questions twice each with today's tool
and with the new one. The PR lists, per question, the findings the old shape pinned that the new shape neither
pinned nor carried as a point. A lost finding that is not carried anywhere stops the work for a decision.

## Out of scope

Folding progress updates; Play on a `/btw`'s replies; the other reading modes from the research; swipe gestures; any instruction to agents
about how to write; compatibility for findings saved before this change beyond drawing their title and text.
