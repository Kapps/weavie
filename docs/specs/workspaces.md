# Workspaces

**Status:** implemented.

A window is a workspace. A remote machine is a place where any workspace can run sessions.

```mermaid
flowchart LR
    subgraph pc["Your computer"]
        W1["weavie window"]
        W2["game window"]
        W3["work-api window<br/>(no local copy)"]
    end
    subgraph devbox["devbox: one runner, one address, one token"]
        R1["weavie worker<br/>its sessions"]
        R2["game worker<br/>its sessions"]
    end
    subgraph work["work-server"]
        R3["work-api worker<br/>its sessions"]
    end
    P["Phone"] --> R1
    P --> R2
    W1 --> R1
    W2 --> R2
    W3 --> R3
```

## Rules

1. A window shows only its workspace's sessions, from this computer and from every remote machine.
2. A workspace is recognised by its main repo, the folder that was opened, through that folder's git `origin`. Two
   spellings of one origin (`https`, `ssh`, any port, with or without `.git`) are the same repo (`RepoOrigin`).
3. A workspace can have sessions in other repos ([multi-repo-workspaces.md](multi-repo-workspaces.md)). They belong to
   the workspace they were started in. Opening such a repo's folder makes it a workspace of its own.
4. A remote machine is added once, on the user's computer, and every workspace can use it.
5. A runner is tied to no workspace and no folder. To limit what it can reach, run it as a user with limited
   permissions.
6. Weavie clones a repo only when the user presses **Clone Here**, and only onto the machine they picked. It never
   copies one to their computer.

## What a window is opened on

`Workspace` (Core) is a folder on this computer (`Local`), a folder on a remote machine with no copy here (`Remote`), or
nothing yet (`None`, the home screen). One `HostCore` serves one `Workspace`, whichever it is. `HostCore.Shows` says
whether a window already has a workspace, and opening one that does brings that window forward.

A `Remote` window's sessions, git, files, terminals and agents all run on its machine. New Session there doesn't offer
this computer, so no code lands on it. Opening the same repo from a local folder gives a second window, which can have
sessions here too. The first stays open until the user closes it, because a message half written there would be lost.

A local folder is known by its path, so two checkouts of one repo on this computer are two windows. Their local sessions
are separate, and both show the same sessions on each remote machine.

On the desktop, `WorkspaceOpener` (Hosting) owns opening one: which window comes forward, what recents remember, and what
the user is told when it can't be opened. Each app supplies only its windows.

Recents (`~/.weavie/recents.json`) holds both kinds, marking a remote one with a cloud and `machine: path`.

## A window finds its workspace on a machine

```mermaid
sequenceDiagram
    participant P as page
    participant H as window's HostCore
    participant R as runner on devbox
    P->>H: machines/connect devbox
    H->>R: GET /workspaces/find?origin=…
    alt a checkout of it was opened there
        R-->>H: its path, folder and bridge token
        H-->>P: the worker's address
        P->>R: bridge WebSocket under that path
    else first time
        R-->>H: no content
        Note over P: New Session on devbox opens the folder list
        P->>H: machines/open or machines/clone
        H->>R: POST /workspaces/open or /workspaces/clone
        R-->>H: its path, folder and bridge token
    end
```

- The page never holds a runner's own token. It asks its own host (`MachineFeature`), which asks the runner
  (`RunnerClient`), and is given the worker's address with the token all of that runner's workers take.
- The machine's answer waits until the workspace's worker is up, so the page's first connection finds it.
- The folder list starts beside the workspaces the machine already has. With none there, and for Open Remote Folder, it
  starts in the home folder of the runner's user. It reads the `origin` of each repo it lists to mark the matching one,
  and searches nothing else.
- A folder with no `origin` can't be recognised on another machine, so its workspace has sessions only where it is.
- With two checkouts of the main repo on a machine, the one opened last is used. A window that is already on one stays
  on it when it reconnects, for as long as that checkout is there.
- A machine needs the main repo before it can hold the workspace's sessions in other repos.

## One worker per workspace

The runner starts one `Weavie.Headless` per open workspace (`RunnerWorkspaces`) and passes each window's requests to the
right one under `/w/<id>/` (`WorkerForwarder`). A worker serves one folder and knows nothing of the others.

- A worker that crashes, hangs or restarts leaves the others running.
- A session belongs to a workspace because it lives in that workspace's worker. Agents list and message only those.
- After a restart, the runner starts the workspaces that had loaded sessions. Any other starts when it is opened.
- A worker runs until the runner stops, whether or not it has sessions, and a folder once opened stays in the list of
  workspaces for as long as it exists.
- Each workspace takes an update when its own sessions are idle ([runner-auto-update.md](runner-auto-update.md)).
- Workers share the files directly under `~/.weavie`, and those kept per repo: its worktree list, recent files,
  corrections and dismissed suggestions. Each save re-reads the file under a lock first, so one never erases another's
  change, and is refused when the file can't be read (`JsonDocumentStore.SharedChange`).
- An ACP agent installed from one workspace shows in another once its agents are reloaded, or its worker restarts.

## In a browser

The runner's address signs in once for the machine, then reopens the workspace that browser had open last. With none
opened yet it shows the home screen, served by a worker with no folder.

On a phone, the workspace's name is a menu of the machine's workspaces and **Open Folder…**. New Session names the machine
instead of calling it "Local". There is one machine, the runner's own, so the folder list has no machine to pick, and it
starts beside the open workspace.

## Left on this computer

A `Remote` window can still leave content on the user's disk: images and previews in the app's browser cache, unsaved
edits and drafts in its session storage, and search terms in `~/.weavie`.
