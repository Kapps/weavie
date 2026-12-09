# Finding cards: design

One page on why. What gets built is in [requirements.md](requirements.md); the order of work is in
[tasks.md](tasks.md). Today's behaviour is in [findings.md](../findings.md).

## Goal

A long turn pins five to ten findings, and each opens to a block of text three or four paragraphs long. The
reader has to scan a column of cards and then a wall inside each one. The goal is that a finding costs a glance
to take in and a key press to go deeper, and that reading while the agent works never loses your place.

## The approach

```mermaid
flowchart LR
    T[A turn's findings] --> C[One card for the turn]
    C --> F["One finding shown, ‹ › to step"]
    F --> P["Points as rows: head + a preview line"]
    P --> O[A row opens in place]
    F --> W[Play: one word at a time in the card's header]
```

- **One card per turn** takes the place of a column of cards. You read one finding and step to the next.
- **Points as rows** take the place of the free-text block. The agent sends each point with a short head, so
  you scan heads and open only the rows you care about.
- **Play** reads a card to you one word at a time, inside the card, with nothing else moving.

## Why this and not the alternatives

| Alternative | Why not |
|---|---|
| Tell agents to write shorter | Tested: findings are not padded (12–15% repeats). Shorter wording cut real content, which is what made ADHD mode lose details. |
| Bullets in free text | Tested: bullets dropped the "why it matters". |
| Keep every finding as its own card | You tried both and said keeping the old view is "just a worse experience". Two views also means two sets of bugs. |
| A full-screen word stream | You asked for no black screen and zero distractions. A band over the card's own header moves nothing. |
| Group findings where they are drawn | The transcript only keeps on-screen rows alive, so grouping there would fight scrolling. Grouping when the conversation is assembled gives the scroller one ordinary row per turn, the same way dashboards already work. |

The evidence for heads: a simulated reader read about half as much of a finding to reach an answer (46% against
78% today) and picked the right row first about 90% of the time. The timing model put the word stream about 40%
slower than reading, which is why it is a button and not the default way to read.

## Decisions you made

| Decision | Your answer | Why it matters |
|---|---|---|
| Old view kept beside the new one? | No. One card only. | Two views means two sets of bugs for a worse experience. |
| Does a steer start a new card? | No. A steer is the same turn. The first finding after a steer gets a marked dot, so the dots show where you steered. | The card stays one per turn, and the steer is still visible. |
| A finding corrected again in the same turn | Updates in place and reads Updated. | A second entry would show the same finding twice in one card. |
| Play on a `/btw`'s results | On the right of its Reply row, under the head's icons. | The reader of a side conversation is at its end, which may be several turns below the card's head; a Results label would be extra surface. |
| Toggle Finding Evidence (`Alt+Shift+Enter`) | Removed. | The card is always open. |
| Shortcuts | `Alt+F` (Option+F on a Mac) focuses the card; `←` `→` step once you are in it; `Ctrl+1` goes back to the prompt box. No chord steps findings from the prompt box. | `Option+Shift+Left/Right` selects by word in a Mac text box, and one rule on every platform is simpler than two. |
| `Space` on a card already played | Plays that card again. | One key, one meaning. You may revisit this. |
| Preview lines | One, with a setting for the number. | |
| Plain-language version | A setting, off by default, with a tip when Play is used without it. | |

## Risks

| Risk | What we do about it |
|---|---|
| Claude pinned fewer findings with every structured tool shape (about 4 a run against 7), and nobody has checked what went missing | The build runs old and new tool on the same questions with real Claude and Codex and lists what is missing in the PR. If real findings are lost, that is a stop-and-ask. |
| The plain-language field is off by default, so Play reads code names until someone turns it on | A tip offers the setting the first time Play is used without it. |
| Turning the plain-language setting on applies to new sessions only | The agent learns its tools when a session starts. The setting says so. |
| Scrolling: a taller finding swapping in under a transcript that rests at its end | The card records the reader's place before any swap or row open, as update folding already does, and a test pins that the card's top stays put. |
| Esc inside a focused card interrupts the turn, as it does anywhere in the agent pane | Unchanged on purpose: Esc keeps one meaning. `Ctrl+1` is the way back to the prompt box. |
| Many existing tests assume one card per finding | They are rewritten in the same change; the largest is the findings end-to-end spec. |
| Findings saved before this change | They still draw as a title and their text. Nothing else is promised. |
