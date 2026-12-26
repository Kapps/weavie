# Diff Against

Status: implemented (comment authoring deferred — see [#218](https://github.com/Kapps/weavie/issues/218))
Last updated: 2026-12-26

Review the working tree against **any ref** — a branch, tag, commit, or expression like `HEAD~2` — through
the **same accept/reject engine a turn uses** ([turn-review.md](turn-review.md)). No forge, no new session,
no checkout: the review arms on the **current** session, and the diff is pure local git. It is **not**
read-only — you **Keep** a hunk to drop it from the pending set and **Revert** one to back it out on disk,
and later Claude edits **accumulate into the same set**. A pull request is the same surface with a forge
attached (comments); see [open-pr.md](open-pr.md). Which files a review lists and what it compares them
with is [review-state.md](review-state.md).

## Commands

| id | title | default key | behavior |
|----|-------|-------------|----------|
| `weavie.diff.against` | Diff Against… | `$mod+Shift+d` | Prompt for a ref (typeahead over local **and** remote-tracking branches — `main`, `origin/main`, incl. the checked-out branch; any commit-ish accepted). A `ref` arg — e.g. Claude via `runCommand` — skips the prompt. |
| `weavie.diff.againstParent` | Diff Against Parent | — | The fixed ref `HEAD^`: the last commit's changes plus anything uncommitted. |
| `weavie.diff.againstHead` | Diff Against HEAD | — | The fixed ref `HEAD`: the uncommitted changes. |

All three are `RunsIn = Web` (the prompt is a web modal, mirroring `weavie.pr.open`). The user's runs funnel into one
host message, `diff-against { ref }`. An agent's runs open the diff on the host, so they work while its session is off
screen; without a `ref`, `weavie.diff.against` needs a page showing the session to prompt in
([commands.md](commands.md#dispatch-flows)).

## Semantics

- **Base = `merge-base(ref, HEAD)`** — so diffing against a branch shows only *this side's* changes since
  the fork point (exactly what a PR shows), and a ref that's an ancestor (HEAD, HEAD^, an old commit) diffs
  from itself. A ref *ahead* of HEAD therefore shows nothing of the other side — never a reversed diff.
- **Current = the working tree** — the changed-file list is `git diff --numstat <base>` **plus
  untracked-but-not-ignored files** as all-added entries (`IGitService.DiffWorktreeAsync`); a brand-new file
  is an uncommitted change, so it is never silently absent. Each file at the base (preserving absent versus
  empty) is its before, its disk content its current.
- **Starting replaces.** A new review, or the same one requested again, replaces the session's review with
  git's answer; a file keeps its kept changes only when its before is unchanged
  ([review-state.md](review-state.md)). There is no confirm: closing approves nothing, so nothing is lost
  that reopening wouldn't show again.
- **Keep / Revert act, exactly as a turn** — **Keep** advances the kept text over the hunk (no disk write;
  it slides to the faded band, marked **Kept** with an inline undo); **Revert** writes the kept content back over the
  hunk **on disk** (an uncommitted backout you then commit). Reverting the last hunk of a file added since
  the ref **deletes** it. A current-side deletion stays in the unified review as a read-only Monaco snapshot
  from the tracked current text, so a rename's delete side and a true deletion never depend on a warm
  working copy. Keep All leaves the review open with everything kept.
- **A review belongs to its branch.** Its source is the branch, the target, and (for a PR) its number; the
  merge-base is derived, never part of its identity. Weavie re-derives it whenever Git metadata changes
  (`HostCore.ReviewHead.cs`):

  ```mermaid
  stateDiagram-v2
    Open --> Open: commit on the branch (merge-base unchanged)
    Open --> Open: merge or rebase moves the merge-base (re-list from git)
    Open --> Open: a change git sees that the review can't account for (re-list from git)
    Open --> Closed: another branch, or detached HEAD, is checked out
  ```

  A branch change closes the review and says so in a toast. A git operation under way (rebase, `git am`,
  bisect, a stopped merge, or anything holding the index lock) makes it wait until it finishes. A PR review
  opens against a freshly fetched `origin/<base>` and follows it, so merging newer base work moves it too. A
  review against `HEAD` or `HEAD^` follows HEAD, so committing reviewed work moves it out of that review.

## The shared review-diff surface

`SessionChangeTracker` owns the durable `ReviewContext` (merge-base, label, and forge identity); comments
are refreshed independently by the host. Both producers **list the review into the session's change
tracker** and then ride the shared turn-review messages; keep/revert need **no** review-specific host code
(the existing `keep-hunk` / `reject-hunk` / … act on `session.Changes`):

```mermaid
flowchart LR
  PR["open-pr flow<br/>(PrNumber > 0, forge comments)"] --> R[ReviewContext · per worktree]
  DA["diff-against &lt;ref&gt;<br/>(PrNumber 0, local only)"] --> R
  R -->|ReplaceReview| T[SessionChangeTracker]
  T -->|review.changes · label + files + diffs| Web[inline-diff · applied mode]
  R -->|review-comments · PR only| Web
  Web -->|keep-hunk / reject-hunk / … | T
```

- The `review.changes` push carries a `label` ("PR #12" / "vs main"), read from the active review, shown in the
  review header, so the surface always names what it's diffing against. It's threaded at the
  one push site (`PushReviewToWeb`), so a plain turn just carries an empty label.
- **Comments are a PR-only overlay.** A PR pushes `review-comments { number, path, comments }` per file, so
  the inline diff anchors threads and shows a **Comment** button beside Keep/Revert. A local ref pushes none
  (no forge behind it → no comment affordance). Authoring a *new* comment inline is deferred (see below).
- **Arming opens + renders the first changed file** (a review surfaces its code; post-turn review parks). A
  switch-in re-surfaces the active review from the **persisted tracker** (`SurfaceActiveReviewOnSwitch`) — no
  per-switch git diff, so the stale-diff race the old fire-and-forget `pr-changes` had is gone.

## Failure surfaces

A toast for the user's own diff, the command's error for an agent's:

- Unknown ref → `'x' isn't a branch, tag, or commit here.` (`ResolveCommitAsync` also rejects option-shaped
  input at the trust boundary — a web-supplied ref can never be read as a git flag.)
- No common history → `'x' shares no history with HEAD — there's no base to diff from.`
- Nothing differs → `No changes against 'x'.` — a review of the same source closes; one of another source
  is left open.

## Deferred

**New-comment authoring** ([#218](https://github.com/Kapps/weavie/issues/218)) — the floating composer is a
Monaco view-zone inside the vscode workbench (shadow DOM), which intercepts its keydowns before the composer's
own submit handler runs. Rendering threads and **replying** work; authoring a brand-new comment via the
composer is deferred until it moves to an app-level overlay outside the view-zone.

## Testing

- `DiffAgainstTests` (Weavie.Hosting.Tests): the flow end-to-end over a real temp repo — HEAD/parent diffs,
  deleted and empty-file snapshots, **a `revert-file` restoring the ref content on disk** (the accept/reject
  unification), unknown ref, empty-diff retraction, merge-base semantics.
- `HostCoreModelCommandTests` (Weavie.Hosting.Tests) and `background-diff.spec.ts` (Playwright): an agent's diff opens
  in its own session while another is on screen, or with no window connected.
- `SessionChangeTrackerReviewSourceTests` (Weavie.Core.Tests): replacing, carry-over, joins, close.
- `GitReviewListingTests` / `GitReviewLiveTests` (Weavie.Hosting.Tests): a review lists only files git says
  changed, and stays git's answer as the worktree changes under it.
- `diff-against.spec.ts` / `open-pr.spec.ts` (Playwright): the user journeys — Diff Against HEAD with a Reject
  that backs the edit out, the ref prompt + multi-file walk, the no-changes toast, and a PR's Keep/Revert +
  Comment coexisting on the one toolbar (render + reply; authoring is `test.fixme`, #218).
