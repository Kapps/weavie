# Multiple sessions and worktrees

**Status:** implemented.

A workspace host owns a catalog of stable session slots. A loaded slot owns one live `HostSession`; a
dormant slot keeps only its worktree metadata. Each client independently selects which live session to
present. Selection is not host state and never determines message routing.

## Slot and incarnation

`SessionSlot` is the rail identity:

```text
id             digest of worktreePath
branchLabel    branch/folder label
name           display name the session was given, or null
repo           the repo the checkout belongs to
worktreePath   workspace root for this slot
managedCheckout whether the checkout lives in Weavie's managed worktrees directory
agentProvider  provider chosen for the session
editorSession  persisted tab and view state
session        live HostSession or null
```

A loaded `HostSession` receives a fresh `SessionAddress(slot, incarnation)`. The slot survives unload/reload;
the incarnation does not. Every session envelope carries both, so work delayed from an earlier backend cannot
enter a newly loaded instance of the same slot.

The id never depends on the branch, so two repos with the same branch name are two slots. A session is found
by `(repo, branch)` through its branch label.

A session goes by its branch until it is given a name, by `weavie.session.renamePrompt` (the session menu and the
palette) or by an agent through `weavie.session.rename`. The name is display only: the branch, the worktree and the
id stay as they are, and a blank name goes back to the branch's. It is persisted in `sessions.json` and goes with the
session when that is deleted. The catalog carries the resolved `label` (messages) and `title` (session list) beside
`branch` and `branchTitle`, so nothing downstream decides which one applies.

The catalog describes both loaded and dormant slots. Only loaded entries carry an address and create a
`ClientSession`. Sessions of one workspace may belong to different repos; see
[multi-repo-workspaces.md](multi-repo-workspaces.md).

## Workspace and managed sessions

A workspace opens with one ordinary session on its home folder, the checkout the user opened. Its label is
usually the current branch (`main` in a typical new repository).

This session has no routing privilege. Weavie does not own that directory, so deleting the session drops it and
leaves the folder untouched. It stays deleted across restarts until it is opened again: by Open Home Folder
Session (`weavie.session.openHome`), or by picking the folder under "Open a branch or folder" on the Sessions
surface, which lists the repository's own folder ahead of its branches.

Managed sessions are backed by git worktrees:

- its branch is checked out once, under the workspace's managed worktree area;
- agent, terminals, files, LSP, hooks, review state, and commands are rooted there;
- the provider choice is stored with the worktree/session metadata;
- reconciliation surfaces every existing non-primary worktree as a dormant slot.

Git remains authoritative about branches and worktrees. Weavie does not duplicate checkout state in the
message protocol.

## Creating and attaching

New Session creates a worktree from an explicit base or from the invoking session's HEAD. Fork Session uses
the invoking session as the base and may seed a handoff prompt. Attach Existing checks out an existing branch
unless it already corresponds to a slot; a branch only a remote has is fetched into a new local
branch, which tracks it wherever git's own branch setup does.

The command returns:

```json
{
  "id": "5c9feadf2b46346b",
  "address": {"slot": "5c9feadf2b46346b", "incarnation": "..."}
}
```

The requesting page chooses whether to select that exact address. The host creates and publishes the slot; it
does not switch an active session.

A setup command runs only for a newly created worktree. Reusing an existing slot or worktree never re-seeds
its initial prompt.

The initial prompt is the new session's opening turn, delivered through the agent's own entry point — never by
writing keystrokes at it. A terminal-backed agent carries it into its launch (Claude's positional prompt
argument, image paths first), consumed by the first launch so a restart never resubmits it; a structured agent
submits it over the protocol once the agent reports idle. Injection is not an option for a terminal agent: its
TUI discards input written while it is still starting, and once running it reads a burst of raw input as a
paste, so the submit key riding that burst becomes text and the turn is never sent — either way the prompt
disappears silently.

## Loading, unloading, and deleting

Loading a dormant slot:

1. creates a new exact-addressed `HostSession`;
2. registers its bus before feature traffic can arrive;
3. starts its agent and shell in the background;
4. publishes the new catalog address.

It does not select the session.

Unloading:

1. clears the slot's live session and publishes the dormant catalog state;
2. removes the endpoint from inbound routing;
3. cancels and drains owned handlers/background work;
4. stops and reaps agent, terminal, LSP, watcher, MCP, and media resources;
5. keeps the worktree and branch.

Deleting first resolves the target, refusing an unknown id. A session on a folder Weavie did not make (the home
folder, or a worktree whose repository is gone) is unloaded and dropped, and its folder kept. Otherwise it classifies
tracked and untracked changes; a non-forced dirty delete fails before teardown. After confirmation it unloads
the backend, removes the worktree the session sits on while keeping its branch — whoever created that worktree
— removes the slot, and publishes the catalog. Git's own refusals are refusals here: a locked worktree can't be
removed, and a non-forced delete of a branchless checkout fails rather than orphaning its commits. The confirm
names the session's pull request while it is still open (known only while the session is loaded).

Every completed delete is recorded in the workspace's `deleted-sessions.json` with the session's branch, pull
request and its state, the provider's id for its main conversation, the time, and who deleted it: the user (any
delete from a page), the agent of a named session, or Weavie (a vanished folder). An agent's delete must give a
`reason`, which is kept; the user's is not asked for. A refused delete records nothing. `listSessions` lists the
records with `includeDeleted`, and an id that names no session says who deleted the session that had it and why.
Weavie's own copy of the conversation still goes with the session. The provider keeps its transcript by folder,
and a new session on the same branch gets the same folder, so `weavie.session.new` with `existing` and `resume`
reopens the deleted session's conversation when it ran the same provider.

A working directory deleted outside Weavie ends its session the same way. Any session-scoped observer that
fails asks one question first — does the working directory still exist — and a missing one is reported once as
the session's end, never as each observer's own failure in git's words. The host then unloads the backend,
removes the slot, reconciles the worktree registry, and says so. The home folder is the exception: its
vanished folder is reported as the workspace failure it is and the slot stands.

## Client model

Each catalog address creates one `ClientSession`. Feature installers run automatically for all current and
future sessions. Session-owned state includes:

- terminal and agent pane state;
- editor tabs/models/view state;
- files, source documents, and reviews;
- LSP configuration and clients;
- git/PR/test/status/attention state.

The shared page renders `selectedSession()`. Switching presentation does not move data between session
objects, ask the host to switch, or dispose background state.

```mermaid
flowchart LR
    C["host catalog"] --> A["ClientSession A"]
    C --> B["ClientSession B"]
    A --> SA["owned state A"]
    B --> SB["owned state B"]
    SEL["client selection"] --> UI["shared editor/panes"]
    SA --> UI
    SB --> UI
```

Same-host and cross-host selection use the same `ClientSession` object. Crossing hosts additionally detaches
the old transient view before attaching the new one; both transports and all durable session subscriptions
remain live.

## Status and attention

Every `HostSession` has its own status machine. Status events update its catalog entry and session state
regardless of visibility. A transition to waiting, idle, or error may raise a session-owned attention event.
The page decides whether sound or OS notification is appropriate from focus and selected-session state.

This is intentionally different from suppressing the event at the host. A background completion must be
observable.

## Commands

Lifecycle commands from the web use the host bus, so load, unload, delete, create, and branch inference do not
need an arbitrary live session endpoint. Their arguments identify an exact target and, when branching from a
session, an exact source. A missing target or source fails; it never falls back to another session.

The same commands are registered on each `HostSession` dispatcher for agent invocation. Handlers that omit an
explicit target act on that owning session. The host never keeps a current-session pointer.

Web-only commands that require mounted presentation use the owning session's `SessionView`. See
[command-responses.md](command-responses.md).

## Resource model

Loaded sessions are intentionally live in parallel: N loaded sessions may mean N agents, shells, language
servers, watchers, and session state graphs. Unload is the explicit resource-release operation. There is no
hidden LRU or automatic background-session eviction.

The web shares expensive presentation infrastructure where safe:

- one Monaco editor widget with session-owned models and state;
- xterm views retained per loaded session and mounted according to presentation;
- one transport per host, multiplexing exact session endpoints.

Sharing a widget must not imply shared domain state.

## Required coverage

- a workspace-checkout session is created whenever absent, including from state persisted without one;
- deleting the workspace-checkout session is refused, with or without force, and it offers no delete in the UI;
- deleting every other session leaves the workspace-checkout session standing;
- host-scoped lifecycle commands work with no loaded session runtime;
- loading reuses a slot but creates a new incarnation;
- old-incarnation traffic is rejected;
- a naive session feature reaches its owner while another session is selected;
- sessions and unrelated feature lanes execute in parallel;
- selection changes neither host routing nor background processing;
- unload drains all owned work and preserves the worktree;
- dirty delete fails before unload; confirmed delete removes only the target;
- every completed delete is recorded with who made it and why, an agent's delete without a reason is refused, and
  `resume` reopens the deleted session's conversation;
- a session whose working directory is deleted underneath it closes itself, with one notice naming it;
- the workspace checkout's vanished folder reports the workspace failure and keeps its slot;
- a discovered checkout's delete removes its worktree; the main working tree and a locked one are refused;
- background completion updates state and raises attention;
- multiple hosts contribute sessions to one rail without sharing buses.

See [session-message-bus.md](session-message-bus.md),
[editor-session.md](editor-session.md), and [remote-sessions.md](remote-sessions.md).
