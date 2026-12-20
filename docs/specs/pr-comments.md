# PR review comments

A session whose branch has a pull request shows that PR's review threads inline in the editor — in the plain
editor, the applied review diff, and the unified review alike — whether or not the PR was opened with
**Open Pull Request**. The user can reply, leave a new comment on a PR line, and edit their own comments; new comments and replies queue into a
pending review submitted once ([pr-review-finish.md](pr-review-finish.md)).
Supersedes the comment sections (Phase 2/3) of [open-pr.md](open-pr.md).

## Ownership

```mermaid
flowchart LR
  Mon[PullRequestStatusMonitor<br/>per session] -->|PR / head / base changed| PRC[PullRequestComments<br/>session-owned, Core]
  Web -->|refresh while visible| PRC
  PRC -->|load · review · thread · reply · edit · submit| Store[IReviewCommentStore<br/>GitHub GraphQL / static fake]
  PRC -->|fetch pull/N/head · merge-base · show| Git[git]
  PRC -->|push pullRequests/comments| Web[pr-comments-store]
  Web --> Ctl[pr-comment-controller<br/>per editor binding]
  Ctl -->|request pullRequests/sources| PRC
  Ctl --> Cards[zone cards<br/>view zone reserves space · card in a layer beside Monaco]
```

- **One source of truth.** The session's `PullRequestComments` holds the comment set for the PR the branch
  monitor detected. A review (`ReviewContext`) no longer owns comments. Refreshes run behind one gate, so the
  newest finished refresh is always the one published.
- **Posting is against the forge's PR head sha**, never local HEAD. The web maps the cursor's buffer line to a
  PR-head line; a line that exists only locally is refused before posting ("push it to comment on it"). A post
  carrying a stale head sha is rejected, and the fresh set is pushed.
- **Anchoring is on the live buffer.** The web diffs the file at the PR head (and at the merge-base for
  left-side comments) against the buffer, so threads follow local edits. A thread whose line changed locally
  sits after the replacement with a *Changed locally* badge and quotes the original line; left-side comments
  quote the removed line; outdated threads (the forge no longer anchors them) sit collapsed at the file's top.
- **Refresh follows visibility, not the agent.** Comments reload when the monitor reports a different PR, head,
  or base (a push moves their lines). Otherwise the web asks for a refresh while the user can see them — the
  selected session in a visible window — on selection, on returning to the window, and every minute. Each poll is
  one GraphQL query (one point of the viewer's 5,000/hour budget, since pending drafts are invisible to REST), and an
  unchanged set isn't re-published.
- **Errors surface on the PR status chip** (warning colour, reason in its tooltip) and inline in the composer
  (a failed save keeps the draft).

## Cards, not view-zone DOM

Each thread reserves its height with an empty view zone and renders as a Solid card in a layer beside
`.monaco-editor` (`editor/zone-cards.tsx`). Keeping interactive DOM out of the view zone gives the textarea
real keyboard input (the workbench swallows keydowns inside Monaco, issue #218) and clamps the card to the
visible code width instead of the longest line.

## Commands

| Command | Default key | When |
|---|---|---|
| `weavie.agent.askAboutLine` — asks the session agent about the cursor line | — | `prCommentable && structuredAgent && !commentFocused` |
| `weavie.pullRequest.comment` — reply to the thread on the cursor's line, else start a new comment | `$mod+alt+c` | `prCommentable` |
| `weavie.pullRequest.submitComment` — adds the comment or reply to the pending review (saves an edit) | `$mod+Enter` | `prCommentFocused` |
| `weavie.pullRequest.postCommentNow` — posts immediately instead | — | `prCommentFocused && !prReviewPending` |
| `weavie.pullRequest.cancelComment` — closes the box; its draft is kept for reopening | `Escape` | `prCommentFocused` |
| `weavie.pullRequest.toggleComments` — hide/show inline threads and their stepping (flips `editor.reviewComments`) | — | — |

In a PR diff with a structured agent, a plain click on nonblank code shows the selection toolbar
at the pointer. The caret stays in the editor and typing edits the file. **Ask agent** and **Attach to
prompt** use the live line and file location, including local edits. Selecting text limits both actions
to the selection. Cursor movement, blank lines and deleted rows do not open line actions. Clicking
a line number in Review Changes opens the file at that line.

Hovering a line that can take a comment shows a "+" in the glyph margin that runs the same action as
`weavie.pullRequest.comment` for that line (`editor/pr-comments/comment-gutter.ts`). Review hints keep out of the
glyph margin, so the "+" shows on every such line without widening the gutter.

Threads are stepped through with review hints by Next/Previous Comment or Hint (`$mod+alt+]` / `$mod+alt+[`), across
files; see [review-points-of-interest](review-points-of-interest/design.md). A thread resolved on the forge (read,
never written) starts collapsed with a Resolved badge.

`prCommentFocused` comes from focus (`[data-pr-comment-input]`). The review chords exclude `commentFocused`,
which is true in any comment box (this one or a selection comment), so Ctrl+Enter there submits the comment
instead of keeping a hunk.

## Card behaviour

- Avatars are the forge's profile photos (the URL rides along with each comment, so no extra requests); a
  monogram in a stable per-login hue stands in when there's none or it fails to load.
- Threads longer than four comments show the opening comment and the latest two behind "Show N more replies";
  bodies taller than ~220px are capped behind "Show more".
- The layer clips with `overflow: clip` so nothing — focus, caret-follow — can scroll it and drift cards off their
  lines. The editor reveals a focused card clear of the floating review toolbar.
- A long draft or wide code block takes wheel input while it can scroll in that direction. Otherwise a vertical
  wheel over a card scrolls the surrounding review in Review Changes or the code in a file tab. A sideways wheel
  scrolls the code horizontally.

## Out of scope

Resolving threads from Weavie, deleting submitted comments, reactions, new comments on removed (left-side)
lines, avatars, and comments on fork PRs (branch detection matches `origin`'s owner).
