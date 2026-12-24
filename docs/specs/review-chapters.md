# Review chapters

A review of a pull request lists its files by path. That order is stable and says nothing about how to read the
change. Chapters give a review a reading order: the files grouped into named steps, read bottom-up, each with what
to know before reading it.

The file order chapters replace is in [review-state.md](review-state.md). The review surface is in
[turn-review.md](turn-review.md) and the overview in [session-overview.md](session-overview.md).

## What the user sees

- **A switch in the review's top bar chooses the order**: Files, Chapters, One Chapter, as three icon segments like
  the tab strip's review switch, since the bar has no room for three labels beside a pull request's title. The bar
  stays in view while the review scrolls, so the switch is always reachable. It belongs to the review it is in and is
  remembered with it.
- **A setting chooses where the switch starts.** `review.order` is `files` (the default), `chapters`, or `chapter`,
  set per machine. With `files`, no plan is made until the switch is moved.
- **`files`** is the review as it is: the folder tree, then every file's diff in path order.
- **`chapters`** replaces the tree in the overview's Changes section with numbered chapters. A chapter row shows its
  title, how many of its files are reviewed, and its line counts, and opens to its files in reading order. The diffs
  follow the same order, with a heading before each chapter's first file.
- **`chapter`** is the same list with one chapter's diffs on screen at a time. Choosing a chapter row shows it.
- **A chapter heading** sits above the chapter's first file: its title, reviewed count and Keep Chapter, a pre-read
  of two or three sentences (what the chapter changes and what to check), and the concepts it builds on. In chapter
  order a bar under the file map always names the chapter being read, with previous and next, its reviewed count and
  Keep Chapter. It never appears or disappears while the review scrolls: that would resize the scroller mid-scroll.
- **A concept** is a name, one sentence, and where it comes from: an earlier chapter, which the row links to, or the
  code as it was before the change. A concept whose source chapter the plan got wrong shows with no link. Concepts
  show under their chapter and nowhere else.
- **Walk Through** on a concept row asks for a [code walkthrough](code-walkthroughs/design.md) of that concept. Nothing
  is written until it is pressed. Its agent-pane card shows progress and permission requests, then the published title,
  stop count, and opening overview. Open walkthrough opens the reader. Details contains the prompt and a link to the
  generation conversation. A stopped or unsuccessful request can be retried on the same card. An expanded
  walkthrough stays in the card strip. Selecting it focuses the request until publication, then opens the reader.
  The requesting concept row shows Generating immediately, offers a retry if generation ends without publishing,
  and opens the published walkthrough from the same action column.
- **Files the plan has not placed** show after the last chapter under New Files, in path order, until they are
  placed.
- **Keep Chapter** keeps every file in the chapter, collapses them, and scrolls to the next chapter's heading. A chapter
  with nothing left to review shows **Next Chapter** in its place while another follows, and Keep Chapter run on it just
  moves on. The last chapter has none to move on to, so finishing it goes back to the first file still pending in an
  earlier one, in either chapter order.
- **Finishing a chapter's last pending file moves on as Keep Chapter does**, whether by Keep File, by keeping its last
  change or by reverting it: to the next chapter's heading, in either chapter order. Once nothing in the review is
  pending, as after Keep All, it stays where it is.
- **Going to a file outside the chapter on screen shows its chapter**: Next File past a chapter's end, undoing a keep
  made in an earlier chapter, or coming back from reading one file.
- **The file map** is drawn in reading order, with a gap between chapters.
- **While the plan is being made** the review stays on Files and fully usable. Beside the switch: a spinner on the
  chosen position, "Making chapters" with the time so far, and Stop. A line runs along the bar's lower edge.
- **When the plan is ready** the review switches to it if the user has not scrolled since asking. If they have, it
  stays where they are reading, the bar says "Chapters ready", and the switch's chapter positions are marked; pressing
  one shows the chapters at once.
- **A plan that fails**, is stopped, or runs past its time says why beside the switch, and the review stays on Files.

Chapters apply to a review of a pull request and to Diff Against. A review of an agent's own edits has no chapters.

## The plan

A session keeps one plan, for the review source it was made for:

| Field | Holds |
|---|---|
| Source | the review it belongs to: the pull request, or the Diff Against target and branch |
| Chapters, in reading order | title, pre-read, concepts, files in reading order |
| Concept | name, one sentence, the earlier chapter that introduces it or none |

The plan outlives the review. Closing a review scraps its files and decisions ([review-state.md](review-state.md)) and
leaves the plan; opening the same source again shows the same chapters and places whatever is new. Opening a
different source replaces it.

A file is in exactly one chapter. The unit is the whole file, never a hunk, so every surface that has one position
per file (tree, map, stepping, Keep File, reviewed) keeps it.

## Making the plan

One [ad-hoc inference](../concepts/ad-hoc-inference.md) call, on the session's own agent, model and effort, the first
time a review shows chapters: when the switch is moved to Chapters or One Chapter, or when the review opens with
`review.order` already set to one of them. A review left on Files makes no call.

- **`inference.enabled` gates the call**, like every ad-hoc query, and its reason is what shows beside the switch.
- **Moving the switch and Rebuild Chapters are the user's own actions.** A review that opens on chapters, and placing
  new files, are automatic, so they also need `inference.allowAutomatic`; without it the switch is where the plan is
  asked for.
- **The call has 5 minutes; placing new files has 2.**

```mermaid
flowchart TD
  O[Review shows chapters] --> S{Plan saved?}
  S -- yes --> H{Files it has not placed?}
  H -- no --> V[Show chapters]
  H -- yes --> P[Place the new files]
  P --> V
  S -- no --> C[Make the plan]
  C --> K{Every file once,<br/>nothing invented?}
  K -- yes --> V
  K -- no --> E[Say why; stay in path order]
```

| Sent | Returned, as typed JSON |
|---|---|
| The pull request's title and the first 2 KB of its description | — |
| Every changed file as a number, its path, and its diff | Chapters: title, file numbers in reading order, pre-read, concepts |

- **The session's model makes the plan.** The query carries the provider and the model and effort the session's agent
  is set to now, in place of the `inference.*` settings every other ad-hoc query reads. The plan costs what a turn on
  that model costs, and there is no model setting for chapters. A terminal Claude session, whose model Weavie cannot
  read, runs the query with no model or effort named, which is that `claude`'s own default.
- **Files are numbers in both directions.** The model cannot write a path, so it cannot write a wrong one.
- **Weavie checks the answer.** Every file number appears exactly once and none is unknown. A plan that fails is
  refused whole and the failure is shown; nothing is repaired or guessed. A concept's source is not part of the
  check: one that names a later or missing chapter is kept as a concept with no source.
- **The prompt is sent whole.** A diff too large for the provider's model fails there, and that failure is the one
  shown. Weavie trims nothing but the description.
- **The model orders by reading the change.** There is no code graph and no language server in the path, so chapters
  work in any language.

## When the review changes

- **New files are placed, nothing moves.** A second, small call gets the saved chapters and the files the plan has
  not placed, and answers with a chapter for each, or a new chapter and the one it follows. Files already placed keep
  their chapter and their order.
- **A file that leaves the review** is hidden from its chapter and returns to it if it comes back. A chapter with no
  files showing is hidden.
- **Rebuild Chapters** makes the plan again from nothing. It is the only way a placed file moves, and it is the
  user's choice.

## Commands

All unbound. Each owns the review it was run from.

| Command | Does |
|---|---|
| `weavie.review.showFiles`, `weavie.review.showChapters`, `weavie.review.showChapter` | The switch's three positions: Show Files by Path, Show Chapters, Show One Chapter |
| `weavie.review.keepChapter` | Keep Chapter, for the chapter under the review position |
| `weavie.review.nextChapter`, `weavie.review.prevChapter` | Move to the next or previous chapter's heading |
| `weavie.review.rebuildChapters` | Rebuild Chapters |
| `weavie.review.stopChapters` | Stop Making Chapters |
| `weavie.review.walkThroughConcept` | Walk Through, for a concept row |

Walk Through starts a side conversation in the review's session with the concept's name, its sentence, and the
chapter's files as the ask. A side conversation publishes a walkthrough the same way the primary does, and does not
interrupt the working agent. It needs an ACP agent; on a session without one the control is shown disabled with that
reason.

## What the trials found

Run on seven merged pull requests of this repository, 25 to 139 files, with a mid-size model.

| Question | Result |
|---|---|
| Does the model matter? | Haiku, Sonnet, Opus and Fable each returned a valid plan for #1284: 38 to 88 s, $0.03 to $1.49, 11 to 14 chapters |
| Does one call return a valid plan? | Pull request #1284 (54 files, 1,474 changed lines): 13 chapters, no file lost or invented, 38 s, 78k tokens in |
| Does the model keep paths straight? | One path mangled in six plans when paths were returned; none in more than 30 calls once files were numbers |
| How large a pull request fits? | 22 to 36 tokens per changed line: about 5,000 to 8,000 lines in a 200k-token context, about 30,000 in 1M |
| Is the order right without a graph? | Against a graph of TypeScript imports and C# type uses: about 1 dependency in 10 read early, 1 in 20 across chapters |
| Does reading the diff fix that? | No: 9% against 12% from file names alone |
| Is a plan repeatable? | No: three runs of one prompt shared 51% to 68% of their groupings, which is why a plan is saved |
| Does placing new files keep the rest still? | Over 10 commits adding 14 files: every earlier file kept its chapter and order; regenerating moved about 4 in 10 groupings |
| Where do tests land? | A test of one file in that file's chapter; integration and end-to-end tests in chapters of their own |

Known weak points:

- **Order is the model's judgement.** A file can be shown before something it uses. Nothing checks it.
- **A concept's source chapter is not reliable.** In the one-call run, four names were credited to two different
  chapters.
- **The pre-read's "check that" is a guess at risk**, not a finding.
- **A plan swells.** Placing only new files grew one chapter from 9 files to 13 where a fresh plan split it.
  Rebuild Chapters is the answer.
- **Every measurement is from this repository**, which is TypeScript and C#.

## Not part of this

- A code graph, from parsed imports or from language servers. It made the order checkable in the trials, and both
  ways to build one cost more than a wrong order does. It can be added behind the same check.
- Ordering hunks. A file that mixes two ideas sits in one chapter.
- Marks for the chapters that need most attention. Asked for at most three, the model always gave three.
- A list of every concept in the overview.
- A walkthrough of a whole chapter.
