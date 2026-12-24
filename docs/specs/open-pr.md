# Open PR

Turn a GitHub pull request into a Weavie session: check out the PR's branch in its own worktree, pull the
PR's review comments into the editor anchored to the lines they're about, and let the user reply to a thread
or leave a new comment without leaving Weavie.

> Status: **building**. Implemented and e2e-tested:
> - **Phase 1 — Open PR → session.** `IPullRequestProvider` (GitHub impl + token discovery —
>   `ListOpenAsync`/`SearchAsync`/`GetAsync`), `IGitService.FetchAsync`/`GetRemoteUrlAsync`, the
>   `list-prs`/`open-pr` messages, the `OpenPrPrompt` picker, the `weavie.pr.open` command. The picker is
>   **forge-side search** (debounced; empty query = recent open) so it scales past any default cap, and accepts a
>   **direct `#N` or pasted URL** that opens by number — the host resolves the branch refs via `GetAsync` (works
>   for any PR, any state). A URL of another repository opens in the workspace's repo with that origin and is
>   refused when the workspace has none.
> - **Phase 2 — the PR diff in the review surface.** Opening a PR lists the working tree against the merge-base
>   with its fetched base branch and **replaces the session's review** with that listing
>   ([review-state.md](review-state.md)), so the PR reviews through the **same Keep/Revert engine as a turn** (walk
>   files ←/→, hunks ↑/↓; later Claude edits accumulate). See [diff-against.md](diff-against.md); the original
>   read-only `pr` mode is superseded (Phase 2 section below).
> - **Phase 3 — comments.** Superseded by [pr-comments.md](pr-comments.md): comments load for any session whose
>   branch has a PR, render as inline cards in every editor, and support reply, new comment, and edit. The
>   comment sections below are historical.
> - **Branch status.** Every loaded session owns a coalesced PR monitor that keeps the status-line chip (which reviews the PR in Weavie) current
>   through long agent turns and retains open/merged/closed state.
>
> - **Staying up to date.** A review says when its pull request has commits the checkout lacks, and **Pull New Commits**
>   brings them in ([below](#keeping-up-with-the-pull-request)).
>
> A Playwright spec (`open-pr.spec.ts`, against a stubbed provider + a local base/head workspace) drives the
> whole journey: pick PR → checkout → diff navigator → walk files → see a comment (`pr-comments.spec.ts` covers
> reply, new comment, and edit).
>
> **Superseded:** the PR overview is the top of the review tab ([session-overview.md](session-overview.md)), not a
> source tab. **Deferred:** host-run *OAuth* (token discovery covers auth meanwhile).

## Why

Reviewing and addressing a PR today means bouncing between the GitHub web UI (to read the conversation) and
the editor (to make the change). Weavie already owns the two halves that matter — a session is a branch on its
own worktree ([multi-session-and-worktrees](multi-session-and-worktrees.md)), and the editor already has a
**diff-review surface**: the post-turn inline-diff navigator that walks a change set hunk-by-hunk and
file-by-file, with a floating toolbar, position label, and per-hunk actions ([turn-review](turn-review.md)).
"Open PR" joins them across **two surfaces, each the natural fit for its half**:

- **The PR overview** (title, description, conversation, checks, changed-file list) opens as the session's
  **pinned main tab**, rendered by a registered **GitHub source** — the source-tab mechanism that just landed
  ([web-and-source-tabs.md](web-and-source-tabs.md)). It's read-only, themed, Claude-readable, and reached by
  resolving the PR URL.
- **The code diff + commenting** lives in the editor's review surface: the PR's `base…head` diff is shown in
  **that exact same navigator you get when Claude ends a turn**, with the PR's comments anchored onto the hunks
  and a composer to answer in place.

So the PR *is* the session — worktree checked out on its head branch, Claude primed with its context, overview
in the main tab, code review in the editor. The read/write split is deliberate and falls out of the source
model (below).

## User journey

1. **Open PR** — `Ctrl/Cmd+Shift+P`-style command *"Open Pull Request…"* opens a picker listing the repo's
   open PRs (number, title, author, branch). Picking one creates (or switches to) a session checked out on the
   PR's head branch, and seeds Claude's first message with the PR title/body/URL.
2. **Read comments** — the session's review comments appear in the editor: a gutter glyph on each commented
   line, and a view-zone thread (author, body, timestamp) under it. A side list groups every comment by file so
   nothing is missed when the file isn't open. Outdated comments (the line moved since) are shown in the list,
   flagged.
3. **Add comments** — from a thread the user can **Reply**; from any line they can **Comment**. The draft posts
   back to GitHub via the API and the thread re-renders with the new comment.

## Architecture

The host owns all GitHub I/O; the web never sees the token and never calls GitHub directly. PR data crosses the
existing web↔host bridge as new message types, exactly like `new-session` / `list-branches` do today
([host-core-unification](host-core-unification.md)).

```mermaid
flowchart LR
  subgraph Web[web · SolidJS]
    Picker[Open-PR picker]
    Overview[main tab · GitHub source<br/>overview · read-only]
    Editor[inline-diff navigator · pr mode<br/>base→head diff + comment zones]
  end
  subgraph Host[HostCore · all four hosts]
    Bridge[WebBridge dispatch]
    Flow[OpenPullRequest flow]
    Src[GitHub source · registered<br/>fetch → html/text]
    Prov[IPullRequestProvider + IReviewCommentStore<br/>forge-agnostic]
    Git[IGitService · fetch + attach<br/>diff base...head + show base:path]
    Sess[SessionManager · slot.Pr]
  end
  Forge[(forge API · GitHub impl)]
  Picker -->|list-prs / open-pr| Bridge
  Overview -->|source-fetch| Bridge
  Editor -->|get-pr-diff / add-pr-comment| Bridge
  Bridge --> Flow
  Flow --> Src --> Prov
  Flow -->|PRs + comments| Prov --> Forge
  Flow -->|diff + base content| Git
  Flow --> Sess
  Bridge -->|source-doc| Overview
  Bridge -->|prs-result / pr-changes / pr-diff| Editor
```

Why host-side: the token must never reach the renderer (untrusted surface), API calls need no CORS dance, and
every host (Win/Mac/Linux/Headless/Remote) inherits the feature by adding it to `HostCore`, not per-OS.

### Session-owned branch status

PR status is owned by the same exact `(slot, incarnation)` as the rest of a session's state. A monitor performs
one branch-filtered provider lookup at a time and coalesces concurrent sync and lifecycle refreshes
into at most one pending lookup. Sync replays its cached snapshot immediately and requests a fresh one; it never
starts a second lookup that can race the session's broadcast state.

The monitor refreshes immediately when a session enters `Working` or `Waiting`, every 30 seconds while it stays
there, and once more when it leaves. `Watching`, an idle session with a live armed script, polls at the quiet rate. GitHub requests use the exact `owner:branch` filter across all PR states
and send the cached ETag so unchanged responses return `304`. They use the provider's existing ambient
credential discovery (environment, `gh`, or git's credential helper), so no separate Weavie sign-in is added.
Open PRs win if a branch has multiple historical PRs, otherwise the newest merged or closed PR remains visible.
A transient lookup error preserves the same branch's last good chip and appears in its tooltip. Webhooks would
remove polling but require an always-on callback and GitHub App installation that remote and local sessions do
not currently have, so they remain a future transport optimization behind the same monitor.

### Keeping up with the pull request

Each status refresh carries the pull request's head commit. When it or `HEAD` moves, `HostCore.PullRequestSync.cs`
fetches that commit once and counts both sides (`GitService.CompareWithPullRequestAsync`). A bar over the review
reports it; nothing is ever pulled by itself.

`branch.<b>.weavie-pr-head` records the last commit the branch and the pull request shared, which is what tells an
author's force-push from commits made here.

| Branch against the pull request | Bar | Pull New Commits (`weavie.pr.pull`, unbound) |
|---|---|---|
| Same commit, or only local commits | none | unavailable |
| Behind | "2 new commits" | `git merge --ff-only` |
| Force-pushed, no local commits | "Force-pushed" | `git reset --keep` |
| Behind or force-pushed, with local commits | "2 new commits · 1 local commit" | disabled: push or rebase them first |
| The check failed | "Couldn't check for updates", git's or GitHub's reason, Check for Review Updates | as last known after GitHub's failure, unavailable after git's |

Both git commands refuse to overwrite an uncommitted edit; the error names the files in the way and nothing moves.
Open editor edits are saved first, so they count as uncommitted edits too. Closing the bar hides it until the pull
request's head changes.

Only the branch the pull request belongs to is ever compared or moved: once the session checks out another one, the bar
goes and a pull is refused.

Opening a pull request whose branch already exists here follows the same table: the branch moves to the pull request's
head when no worktree holds it and nothing would be lost, and otherwise opens where it is, under the bar. A pull request
from a fork only shares the branch's name, so an existing branch is never moved for one; opening it says when that branch
isn't at the pull request's head.

### Two seams: git for the diff, a forge-agnostic provider for PRs + comments

The work splits cleanly along what each piece actually needs:

- **The diff is git, not GitHub.** A PR's `base…head` diff is a local operation once both refs are fetched —
  no API call. It belongs on `IGitService` alongside the existing worktree operations, so it's the *same* diff
  machinery for any branch comparison (a fork's branch, a local topic branch, a PR), not a PR-only path.
- **PRs and comments are forge operations, behind a forge-agnostic interface.** Listing PRs and
  loading/adding comments do need a remote API — but the host shouldn't know it's *GitHub*. The seam is a
  provider-agnostic interface; **GitHub is one implementation**, so GitLab/Bitbucket/Gitea slot in later
  without touching the session flow or the editor. This is the same seam strategy as `IGitService` and the
  stubbed `claude` ([integration-testing-strategy](integration-testing-strategy.md)) — the integration harness
  runs against a fake provider.

**`IGitService` additions** (`Weavie.Core.Git`):

```csharp
Task FetchAsync(string repoDir, string remote, string refName, CancellationToken ct);                 // git fetch origin <ref>
Task<IReadOnlyList<DiffFile>> DiffRefsAsync(string repoDir, string baseRef, string headRef, CancellationToken ct); // base...head, name + ±counts
Task<GitFileSnapshot> ReadFileAtRefAsync(string repoDir, string refName, string path, CancellationToken ct); // git show <ref>:<path> — existence + baseline
Task<string?> GetRemoteUrlAsync(string repoDir, string remote, CancellationToken ct);                 // remote URL → forge + repo selection
```

`DiffRefsAsync` feeds the `←`/`→` file axis (`pr-changes`); `ReadFileAtRefAsync` supplies each file's diff
**baseline** (current comes from the worktree on disk). Three-dot `base...head` diffs against the merge-base,
so it's exactly what GitHub shows.

**Forge-agnostic review provider** (`Weavie.Core.Review`, parallel to `Weavie.Core.Git`):

```csharp
public interface IPullRequestProvider {                       // discover + list PRs for a repo
    Task<IReadOnlyList<PullRequestSummary>> ListOpenAsync(RepoRef repo, CancellationToken ct);
    Task<PullRequestDetail> GetAsync(RepoRef repo, int number, CancellationToken ct);
}

public interface IReviewCommentStore {                        // load / add / reply — the "similar interface for comments"
    Task<IReadOnlyList<ReviewComment>> ListAsync(RepoRef repo, int number, CancellationToken ct);
    Task<ReviewComment> AddAsync(RepoRef repo, int number, NewReviewComment draft, CancellationToken ct);
    Task<ReviewComment> ReplyAsync(RepoRef repo, int number, long inReplyTo, string body, CancellationToken ct);
}
```

The DTOs are forge-neutral. `ReviewComment` carries what anchoring needs:
`{ id, path, line, side, originalLine, commitId, diffHunk, author, body, createdAt, inReplyTo, isOutdated }`.
`RepoRef { host, owner, name }` is derived from the remote URL.

**GitHub is the implementation.** `GitHubReviewProvider` (implementing both interfaces) is `HttpClient`-backed
against `https://api.github.com` (a `github.apiBaseUrl` setting leaves room for GitHub Enterprise). **Auth is
its concern, not the interface's** (see below). Which implementation the host constructs is chosen from the
remote URL: `GetRemoteUrlAsync` is normalized — `https://github.com/owner/repo(.git)`,
`git@github.com:owner/repo.git`, `ssh://git@host/owner/repo.git` — to `RepoRef` by taking the last two
non-empty path segments (stripping `.git`); the `host` selects the provider. The user never types owner/repo.

### The PR overview as a registered GitHub source

The overview tab is a **`source`** ([web-and-source-tabs.md](web-and-source-tabs.md)), not a bespoke surface: a
GitHub source plugin registered in Core the same way settings/commands are, which is also what exposes the PR's
text to Claude.

```ts
const githubSource: Source = {
  id: "github",
  match: (t) => /github\.com\/[^/]+\/[^/]+\/pull\/\d+/.test(t),   // claims PR URLs
  icon: githubMark,
  auth: githubOAuth,                                              // host-run, system browser, secure store
  fetch: async (target, token) => {                              // → { html, text, icon, title }
    // calls IPullRequestProvider/IReviewCommentStore + DiffRefsAsync, projects to html (human) + text (Claude)
  },
};
```

- **Read-only render — with one principled write exception.** The source *renders* read-only (description,
  conversation, checks, file list), which is exactly right for an overview. Writes split by **comment class**:
  - **Review comments** (inline, anchored to a diff line/hunk) are written from the **editor diff surface**
    (Phase 3), where you're looking at the code — never from the overview.
  - **PR-scoped / conversation comments** (the general thread) naturally belong to the overview, so **replying
    to the conversation from the overview** is the one sensible write here — but this stays **a detail of the
    GitHub source implementation, not the generic `Source` contract**. The generic interface remains
    read-only (`match`/`fetch`/`auth`/`icon`); the GitHub overview *internally* renders a reply composer and
    posts through `IReviewCommentStore` (its issue-comment path). So the generic model's "no write-back" holds
    unqualified — only this implementation reaches further, and only for an append-only comment, never the
    source's read `fetch`.
- **Routing + opening.** Resolving the PR URL matches the source and opens a `source` tab; the host also pins
  it as the session's main tab. Because routing is URL-based, **pasting a PR link** opens it natively too. A
  click on a file in the overview's file list routes through `reveal-file`, which in a PR session opens that
  file in the editor's `pr` diff mode — the overview is the entry into the code review.
- **Layering.** The source plugin is *presentation*; it consumes the same `IPullRequestProvider` /
  `IReviewCommentStore` / `IGitService` data layer the diff surface does, projecting it to `html`/`text`. One
  data layer, two renderings (native overview, Monaco diff).

## Authentication

Modeling GitHub as a **source** mostly settles this: the source model already prescribes a host-run **OAuth in
the system browser** with the token in the **OS secure store** (DPAPI / Keychain / libsecret), shared by every
source ([web-and-source-tabs.md](web-and-source-tabs.md)). So GitHub's `auth: OAuthDescriptor` is the *primary*
path — the same "Sign in" flow as Notion, not a GitHub-special mechanism — and the **secret-storage question is
answered** (the source store, no new "secret setting kind" needed). What remains GitHub-specific is registering
a Weavie GitHub **OAuth app/client** to point the descriptor at.

The one gap the source OAuth doesn't cover is **headless / remote** ([remote-sessions](remote-sessions.md)):
there's no system browser on a server, so an interactive flow can't run. There a **configured token** is the
answer. So the resolution is two-pronged, not a long precedence chain:

- **Desktop → OAuth (the source flow).** A *"Sign in to GitHub"* button → consent in the real browser →
  short-lived, refreshable token in the secure store. Fine-grained, *Pull requests: read/write* scope.
- **Headless / a token already on the box → discovery.** `github.token` setting (a fine-grained PAT) →
  `GITHUB_TOKEN`/`GH_TOKEN` env → `gh auth token` → `git credential fill`. This is legitimate server credential
  provisioning, and doubles as a zero-config convenience on a dev box that already has `gh`/a git credential.

```mermaid
flowchart TD
  Ctx{context} -->|desktop, interactive| O["OAuth · system browser<br/>token → OS secure store"]
  Ctx -->|headless / configured| T["github.token → env → gh → git credential"]
  O --> USE[token]
  T --> USE
  USE -->|none| E["'Connect GitHub' affordance"]
```

Because both feed one resolved token into the GitHub provider, the provider doesn't care which produced it.
Auth stays the **GitHub implementation's** concern — the provider interfaces are credential-agnostic, and
another forge brings its own descriptor.

## Phase 1 — Open PR → session on its branch

The tractable, fully-testable core; reuses the existing attach-existing-branch machinery end to end.

**Messages** (added to `HostBoundMessage` / the `Dispatch` switch, mirroring `list-branches` / `new-session`):

- `→ list-prs { id }` ⇒ host replies `prs-result { id, prs: PullRequestSummary[] }`
- `→ open-pr { number, headRef, title }` ⇒ host runs the flow below; failure surfaces as a toast

**Host flow** (`OpenPullRequestAsync`, in `HostCore.Sessions`):

1. `git fetch origin <headRef>` so the PR branch exists locally (new `IGitService.FetchAsync`; validate
   `headRef` with the existing `GitService.IsValidBranchName` before it reaches git).
2. Attach a session on it via the existing `AttachExistingSessionAsync(headRef)` — which already de-dupes to an
   existing session, handles the user-owned workspace checkout, provisions the worktree, and switches.
3. Record the PR on the slot (`SessionSlot.Pr`, see below) and seed Claude's first prompt with the PR
   title + URL + body for context. The prompt frames the session as **review-only** — Claude reviews the
   changes and does not edit the branch unless the user explicitly asks for a change.
4. Open the PR's URL through the resolver — matching the registered **GitHub source** — and **pin it as the
   session's main tab**, so the session lands on the PR overview. (Resolving a URL also means a pasted PR link
   does the same thing.)

**Source + auth.** Phase 1 registers the GitHub source (match + `fetch` → overview `html`/`text`) and wires its
OAuth (the source's host-run flow), since opening the overview tab needs both. The provider's `ListOpenAsync`
backs the picker; the source's `fetch` backs the tab. No secret store to build — the source model supplies it.

**UI.** An `OpenPrPrompt.tsx` using the Sessions composer's interaction patterns: a typeahead list of open PRs (number · title ·
@author · branch) with the same keyboard-first affordances. Reached by a new web command `weavie.pr.open`
(*"Open Pull Request…"*) with a default keybinding and a palette entry, plus an entry on the session-rail "+"
menu — every action advertises its shortcut, per the keyboard-first rule.

## Phase 2 — The PR diff in the post-turn review surface

> **Superseded by [diff-against.md](diff-against.md).** The read-only `pr` mode + parallel `pr-changes` /
> `pr-diff` / `get-pr-diff` message set described below was **replaced**: the PR diff now runs through the
> **unified turn-review engine** (Keep/Revert against befores listed from git), with
> Comment/Reply kept **alongside** Keep/Revert on the one applied toolbar. The `pr` render mode and its three
> messages are gone; comments ride an additive `review-comments` message. The rest of this section is retained
> as the record of the original (read-only) design.

A PR *is* a diff — `base…head` — so it renders in the **same inline-diff navigator the post-turn review uses**
([turn-review](turn-review.md)), not a second viewer. Switching to a PR session arms that surface fed with the
PR's diff; you walk it with the same chords (`↑`/`↓` hunks, `←`/`→` files), the same floating toolbar, and the
same `file i/N · change j/M` label. The comments anchor onto the hunks, and the per-hunk action is repurposed
from Keep/Revert to **Comment/Reply**.

### Feeding the PR diff into the existing renderer

The renderer already takes a `(baseline, current)` pair per file and computes hunk geometry with VSCode's
differ — that's what `turn-diff` carries today. The PR maps straight onto it:

- **baseline** = the file at the PR's merge-base (`git show <base>:<path>`, supplied by Core).
- **current** = the file on disk in the worktree (the PR head — and, naturally, any edits made since, so a fix
  the user/Claude just made shows as a further change over the PR).

So Phase 2 adds a **`pr` mode** to `inline-diff.ts` beside the existing `applied` / `review` / `view` modes,
reusing all of the navigation, labeling, and decoration code. It does **not** reuse the *turn-review state
machine* (the keep/revert baseline-advance is for your own working-tree edits, not for an already-committed
PR) — instead a parallel, simpler message set feeds the same UI:

- `→ pr-changes-request { number }` ⇒ `pr-changes { number, files: [{ path, name, added, removed }] }` — the
  file axis (the `←`/`→` walk), the PR analogue of `turn-changes`.
- `→ get-pr-diff { number, path }` ⇒ `pr-diff { number, path, baseline, current, comments: ReviewComment[] }` —
  one file's base→head pair plus the review comments anchored in it, the PR analogue of `turn-diff`.

The host builds these by composition: `pr-changes` from `IGitService.DiffRefsAsync(base, head)`, and each
`pr-diff` from `ReadFileAtRefAsync(base, path)` (baseline) + the worktree file (current) + `IReviewCommentStore.ListAsync`
(comments). The diff is pure git; only the comments touch the forge.

### Comments anchored on the diff

Each `ReviewComment` carries `(path, line, side, commitId, diffHunk)`. Within the file's diff the web renders
each thread as a **view-zone under its line** — the same view-zone mechanism the faded "accepted" band and
ghost-deletions already use — showing author, body, timestamp, collapsible to a gutter glyph. Because comments
ride the diff they sit exactly on the hunk they're about.

- **Outdated comments** (the line moved since the comment's `commitId`) can't be placed on the current diff, so
  they surface in the navigator's file label / a thread list for that file, flagged — never mis-anchored.
- **Untrusted content.** Comment bodies are external user input — sanitized through the existing `dompurify`
  path before rendering, like any markdown the app shows.

## Phase 3 — Adding comments

- **Reply** in a thread → `add-pr-comment { number, inReplyTo, body }` → `IReviewCommentStore.ReplyAsync`.
- **New comment** on the current hunk/line → `add-pr-comment { number, path, line, side, body }` →
  `IReviewCommentStore.AddAsync` (the host supplies `commitId` from the PR head). On success the host re-pushes that
  file's `pr-diff` so the thread re-renders; failure toasts and keeps the draft.
- The composer (a small editor input) is a view-zone, opened either from a thread's **Reply** or as the diff
  navigator's repurposed per-hunk action — where post-turn review shows **Keep**, PR mode shows **Comment**
  (`$mod+Enter`), reusing the toolbar's existing action slot and scope label. **Comment (`$mod+Enter`)** posts,
  Esc cancels — shortcut read from the command catalog and advertised on the button, per the keyboard-first rule.

## Session ↔ PR association

`SessionSlot` gains an optional `PullRequestRef Pr { number, title, url, headRef }`. It's:

- shown on the rail chip (a small PR badge + number) so a PR session is recognizable;
- persisted alongside the worktree/rail state so reopening Weavie restores the association and re-fetches
  comments;
- the key the comment messages use to know *which* PR the active session is reviewing.

## Testing

Per [integration-testing-strategy](integration-testing-strategy.md), stub the forge at the provider seam: a
`FakeReviewProvider` (implementing `IPullRequestProvider` + `IReviewCommentStore`) returns canned PRs and
comments so a full journey (picker → open-pr → fetch → branch checkout → diff render → comment → add) is
deterministic and never touches the network — the forge analogue of the stubbed `claude`. The diff half needs
no stub: `DiffRefsAsync` / `ReadFileAtRefAsync` run against a real throwaway git repo, like the existing
worktree tests. Pure units cover URL→`RepoRef` normalization and the token-source precedence. The
`npm run capture` recording drives the picker and the comment thread against the fake provider.

## Security

- Token stays host-side; never logged, never crosses the bridge to the web.
- Web-supplied `headRef` / branch names pass `GitService.IsValidBranchName` before reaching `git` (no
  option/ref smuggling), matching the existing trust boundary.
- `git fetch` uses an explicit `origin <ref>` refspec, never web-supplied raw refspecs.
- Comment bodies (external) are sanitized before render — both in the diff surface's view-zones and where the
  GitHub source projects the conversation into its `html` (the source is a trusted plugin, but the PR's *content*
  is still external user input it must sanitize).
- PAT scope guidance: fine-grained, *Pull requests: read/write* on the selected repos only.

## Phasing

1. **Open PR → session + overview tab.** `IPullRequestProvider` (list/get PRs) with the `GitHubReviewProvider`
   impl + repo selection from the remote URL, `IGitService.FetchAsync`, the `open-pr` flow, the picker/command,
   the registered **GitHub source** (`fetch` → overview) opened as the pinned main tab, and **OAuth** (the
   source's host-run flow) with token discovery as the headless/convenience fallback. ← the first PR.
2. **The PR diff in the review surface.** A `pr` mode in `inline-diff.ts` fed the `base…head` diff
   (`pr-changes` / `pr-diff` from `DiffRefsAsync` + `ReadFileAtRefAsync`), `IReviewCommentStore.ListAsync` with
   the comments anchored as view-zones on the hunks, the slot↔PR association + persistence, and `reveal-file`
   from the overview file list opening `pr` mode.
3. **Adding comments.** `IReviewCommentStore.AddAsync` / `ReplyAsync`, the composer.
```mermaid
flowchart LR
  P1[1 · Open PR → session + overview] --> P2[2 · Diff + read comments] --> P3[3 · Add comments]
```

## Open questions

- **OAuth app** — a Weavie GitHub OAuth app/client must be registered for the source's `auth` descriptor to
  point at (the source model supplies the *flow* + secure store; this is the GitHub-specific registration). Who
  owns/operates it?
- **Push/refresh** — poll the PR for new comments while a session is open, or refresh only on focus/manual? (The
  remote-session webhook plumbing could feed this later.)
- **Overview ↔ diff navigation** — the file list in the source overview links into the editor `pr` diff via
  `reveal-file`; confirm that a `reveal-file` in a PR session opens `pr` mode (not a plain file tab), and how the
  overview tab and the diff coexist on screen (the diff opens beside/over the pinned overview tab).
