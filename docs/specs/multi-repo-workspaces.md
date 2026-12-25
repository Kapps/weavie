# Multi-repo workspaces

**Status:** building.

A workspace holds sessions from any number of git repositories. A monorepo session and an infra session sit on
one rail, read each other's worktrees, message each other, and each opens its own pull request.

## Terms

- **Workspace** — the window, one to one. It has a **home folder**: the folder that was opened, a git repository
  or a plain folder such as `~/Code`. Its identity, layout, session list, and runner token come from the home folder.
- **Repo** — a git repository some session of the workspace lives in. There is no list of repos to maintain: a
  workspace's repos are the repos of its sessions. No repo is the main one.
- **Session** — one worktree of one repo, or the plain session on a home folder that is not a repository. A
  session never spans repos.

```mermaid
flowchart LR
    W["workspace (home folder)"] --> S1["session: monorepo main"]
    W --> S2["session: monorepo feature/pay"]
    W --> S3["session: infra feature/pay"]
    S1 & S2 --> R1["repo: monorepo"]
    S3 --> R2["repo: infra"]
    R1 & R2 --> ST["worktrees, setup command, test profile,<br/>auto-config, suggestions, corrections, recent files"]
```

## Ownership

`HostCore` owns the workspace: the bus, the session catalog, layout, command usage, workflow documents, and
decision history. A `Repo` owns everything a git or repo-settings question is asked of: its root, its worktree
manager and setup/teardown commands, its auto-config, suggestions, corrections corpus, and recent files. Repo
state lives under `~/.weavie/workspaces/<id of the repo root>/`, the key the repo's settings overlay already
uses, so a repo has the same state whichever workspace reaches it.

A repo's test profile, suggestions, and recent files reach the page under the repo's root: all of them in the
hello, then each as it changes. A `ClientSession` knows its repo, so the page reads a session's state by it.

Every `SessionSlot` names its `Repo`. The host has no root to ask git about: pull request lookup and Open PR,
branch listing and naming, the default-branch fetch, the worktree setup command, the test profile, and the
default workflow all resolve from the session's repo. A plain home folder is a repo without a worktree manager,
so a worktree session there is refused by name.

On the page, a repo is reached only through a session. A surface that outlives one step (Open Pull Request,
the Sessions composer, Diff Against) is opened for a `ClientSession` and sends every request to that session or
names its repo in the request; nothing resolves a session or a repo from the selection at request time, because
the selection can change while the surface is open.

The selection chooses what is rendered and never the target of an action. `selectedSession` is read only where
a render or a command starts: `App.tsx` (the top-level render, which hands the session down as props and holds
the session Sessions was opened from), the command registry's scope capture, and an OS-forwarded open. Everything
else receives its session: a parameter or prop, the command's `context.session`, or the session captured when the
surface opened. A surface opened for a session closes, and says so, when that session ends (`createOwnedSurface`);
an action that needs its session on screen refuses visibly once it is not (`requireOnScreen`). "Am I the one on
screen" is `isSelected(session)`. Work that runs only for the session on screen, such as Find in Files' one
projected result set or a `when` key (`onScreenContext`), is a `whileOnScreen` scope.

Three lint rules fail `biome check` on any other mention, each with its own allowlist in `biome.json`:
`selected-session.grit` (`selectedSession`), `selection-listener.grit` (`onSelectedSession`: also the rail, which
ends its pending highlight on a commit, and the editor, whose one Monaco host presents the session on screen) and
`active-backend.grit` (`activeBackendId`; given a session, its backend is `backendIdOf(session)`). Each rule matches
the name as an identifier, an import or export name, or a string or template literal, so an alias, a re-export and
`bridge["selectedSession"]` all fail; `src/selection-lint.test.ts` runs Biome over those fixtures. Unlinted, because
they name no session or address: `isSelected`, `requireOnScreen`, `registerViewFeature` and `whileOnScreen`
(scoped to the session they install for), and `activeBackendPhase`/`activeBackendOffline` (the status shown for
the backend on screen). The registry's session-less dispatchers (`dispatchCommand`, `runCommandWithFeedback`,
`captureCommandRunner`) capture the selection as a command starts; a surface that holds a session dispatches in
it instead.

The rules are syntactic, so they cannot see a value once it has left an allowed file: a session `App.tsx` passes
down, or one a view-feature installer receives, can still be kept past its scope and used as a target later; an
allowed file can export a new accessor; and a property name computed at run time (`bridge[name]`) names nothing to
match. Those stay review's to catch.

The repo of a worktree is git's answer (`git worktree list` from that worktree), never a stored copy. Restoring
a workspace asks it for each saved session outside the home repo, all of them side by side. A saved session git
can't place, whose worktree is still on disk, stays listed with a startup notice that says why, and can't be
loaded. It returns to its repo, loaded if it was saved loaded, at a later start once git can place it; deleting
it drops the session and keeps the folder.

## Sessions

- A workspace opens with a session on its home folder. Weavie did not make that folder, so deleting the session
  drops it and keeps the folder; it stays deleted across restarts until Open Home Folder Session
  (`weavie.session.openHome`) or opening the folder brings it back. When the home folder is a
  repository, its existing worktrees are listed as dormant sessions.
- Any other repo shows only the sessions created in this workspace.
- Every repo's own folder can host one session. `weavie.session.new` with `folder: true` opens it, and so does
  opening the branch checked out there, since git checks a branch out once. The Sessions surface lists the
  folder first under "Open a branch or folder", with that branch. Deleting such a session keeps the folder.
- `weavie.session.new` takes `repo`, the folder of any repository on the host or of one of its worktrees
  (relative to the invoking session's worktree, `~` allowed), defaulting to the invoking session's repo. A folder
  inside a repository names none, and a start from no session has to name its repo. An agent asked to "create a session for the
  infra changes" passes the infra path. The new-session composer lists the home folder's repo and every repo the
  workspace has had a session in while its folder exists, preselecting the selected session's, and takes a typed
  path for any other; it always sends the repo it shows. `weavie.session.forgetRepo` drops a remembered repo
  that has no session here.
- A repo joins the workspace once a session's worktree exists in it and leaves with its last session, so a
  refused start configures nothing.
- Fork and `base: "source"` stay in the source session's repo. So does Open PR, except for a pasted URL of
  another repository: that opens in the workspace's repo whose `origin` it names (a session's, a remembered
  one, or the home folder's) and is refused when there is none. When several repos share that `origin`, the
  first in session order is used.
- A slot's id is the digest of its worktree path, so two repos with the same branch name are two sessions with
  two addresses. The session on a branch is the one on the worktree git has that branch checked out in, never
  a match on an id or a label.
- Chips show a repo label only when the workspace's sessions span more than one repo, and then every chip does.

## Across sessions

`listSessions` reports each session's `repo` and `worktree`, so an agent can read a sibling session's files. `readSession` and `messageSession` are unchanged: one workspace is one host and one catalog.

Reading needs no permission machinery. Measured against Claude Agent 0.107 and Codex 2.6: Codex reads outside
its folder in every mode; Claude asks outside bypass mode, and `agent.allowAllPermissions` answers it, after
which Claude allows that directory for the rest of the session. ACP `additionalDirectories` is not used: on
Codex it also grants unprompted writes.

Changes to another repo go through a session in that repo. An agent that edits a sibling worktree directly is
not stopped, and that edit is outside its own session's review, like any edit outside a session's worktree; it
appears in the owning session's branch diff.

## A plain home folder

Opening `~/Code` gives one session rooted there, with no branch, pull request, or worktree. Its agent sees the
repositories beneath it and creates sessions in them. Files it edits in those repositories are reviewed in its
own turn review and land in each repository's own checkout. Its file index lists each of those repositories
through that repository's git, so what a repository ignores stays out of it.

## Limits

- A session's repo is on the machine the session runs on. A remote machine needs the workspace's main repo before it can
  hold sessions in the others ([workspaces.md](workspaces.md)).
- A worktree loaded in two workspaces at once runs two agents on one saved conversation. Nothing prevents it.
- Two workspaces holding the same repo each keep the worktree registry in memory; reconciliation against git
  repairs a row one of them overwrote.
- A session on another repo's own checkout is not offered; its branch can't be checked out a second time.

## Required coverage

- the same branch name in two repos gives two sessions with distinct addresses;
- setup command, teardown command, test profile, and auto-config come from the session's repo;
- pull request status, and Open PR by number, use the session's repo's origin;
- a pull request URL of another of the workspace's repos opens there, whether that repo has a session or is only
  remembered and whether or not the source session's repo has a GitHub origin; one of an unknown repo is refused;
- a restart restores a session in another repo and lists none of that repo's other worktrees;
- deleting a session in another repo removes that repo's worktree;
- a plain home folder hosts a session in a repository beneath it;
- the first session in a repo runs its auto-configured setup command;
- a refused start leaves the repo out of the workspace, and a repo leaves with its last session;
- a saved session whose repo is unreachable at startup stays listed, is deleted with its folder kept, and
  returns to its repo at a later start;
- the home folder's session is deleted with its folder kept, stays deleted across a restart, and is reopened by
  command;
- a repo's own folder is opened as a session by name and by the branch checked out there, for the home folder
  and for another repo, whose session survives a restart and keeps its folder when deleted;
- a repo is still offered for a new session after its last session and a restart, until its folder is gone or
  it is forgotten;
- a restart restores several sessions of one other repo into that one repo;
- repo labels appear on every chip with two repos and on none with one;
- an agent creates a session in another repo with `weavie.session.new` and reads it through `listSessions`.
