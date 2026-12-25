# Remote sessions

**Status:** implemented.

A remote backend is the same `HostCore` graph as a native workspace, hosted by `Weavie.Headless` and reached
through an authenticated WebSocket. The page may keep several local and remote `HostConnection` objects open
at once. Every connection and every session continues processing its own traffic; selecting a session changes
presentation only.

## Placement

```mermaid
flowchart LR
    subgraph client["local page"]
        UI["shared UI"]
        HC1["HostConnection local"]
        HC2["HostConnection remote"]
        CS1["ClientSession A"]
        CS2["ClientSession B"]
        UI --> CS1 & CS2
        HC1 --> CS1
        HC2 --> CS2
    end

    subgraph worker["remote Weavie.Headless"]
        CORE["HostCore"]
        S["HostSession B"]
        DISK["worktree + tools + credentials"]
        CORE --> S --> DISK
    end

    HC2 <-->|"session envelopes over wss"| CORE
```

Rendering stays in the local page:

- Monaco and xterm;
- command palette, rail, layout, and notifications;
- LSP clients.

Workspace-dependent services stay beside the remote files:

- agent and shell processes;
- file provider and workspace watcher;
- language servers;
- hook bridge, IDE-MCP, change tracking, git, and reviews.

Files and LSP use the remote session bus. No local filesystem abstraction pretends remote paths are local.

## Client aggregation

The web owns one `HostConnection` per connected backend. A connection owns:

- its transport and connection phase;
- host bus and host incarnation;
- full session catalog;
- one `ClientSession` per exact live address;
- host-scoped settings/catalog state.

`registerHostFeature` installs a host feature on every current and future connection.
`registerSessionFeature` does the same for every current and future `ClientSession`. Feature authors do not
enumerate backends or filter messages by the selected backend.

The rail combines the catalogs. A session chip holds its actual `ClientSession`, so selecting a local or
remote chip is the same operation. Selection:

1. changes the local render source;
2. detaches the old view if it was on another host;
3. attaches the new exact session view.

The selected session and the machine last used for a new session belong to the workspace
(`~/.weavie/workspaces/<id>/rail-state.json`), so a folder never opens on another folder's session or machine.

Background sessions still receive terminal output, agent events, editor state, LSP, status, and attention.
An agent completion on an unfocused remote session therefore updates its transcript and may play the local
notification sound.

## Runner and worker

One runner serves one machine: an address, a token, and one supervised multi-session `Weavie.Headless` worker per open
workspace. [workspaces.md](workspaces.md) covers how a window finds its workspace there. The runner forwards each
workspace's requests, its bridge WebSocket included, to that workspace's worker under `/w/<id>/`, unchanged; the worker
checks them. Stopping the runner ends the forwarded connections.

The runner's root is the canonical browser entry. The user submits the runner token once; the runner stores it in a
host-only persistent cookie, waits for the worker, establishes the workers' token-derived cookie, and redirects to the
workspace's own path. Neither credential enters a URL, script, DOM, or referrer. The machine API (`/workspaces`,
`/folders`) ignores that cookie and is Bearer-only. It also takes the workers' token, with which a worker's page lists
and opens the folders of its own machine.

The workers' credential is a 128-bit, versioned HMAC derivation of the runner token. It is distinct from the
runner credential, shared by the machine's workers, and stable across runner restarts, so retained browser storage and an
installed PWA keep working.

The runner's token is in `~/.weavie/credentials/runner.key`, readable only by its account. The first start creates it. To
change it, replace the file's text and restart the runner, which rotates both credentials. The runner sends each worker
its token as the first line of standard input. Neither token is ever an argument, which every account on the machine can
read, or an environment variable, which agents and shells would inherit, and neither is printed.

Worktree sessions are created inside the worker through the same shared `HostCore` flow used locally. The runner does not
create one process per session.

An agent is added with **Add Remote Agent…** (`weavie.session.connectRemote`): the last entry of the New
Session location list, the File menu, the palette, and the cloud panel that appears once one is registered. The
same command adds one directly when an agent passes `name`, `url` and `token`; it runs on the user's device and
saves nothing unless the runner answers. A token passed that way is recorded in the agent's conversation; the
form keeps it out. `weavie.session.disconnectRemote` forgets one by name.

Registered agents are persisted by the local host as `{name, url, token}`, once for every workspace, and stay there: the
page knows only their names. On every connection attempt it asks its host where the workspace is on that machine, and is
given its worker's address with the workers' token. Asking also starts the worker after a restart. Changing the runner token rotates the workers' token too.

## Authentication and TLS

Headless has two explicit listen modes:

- local loopback mode;
- remote mode, which requires a token.

Binding a network interface without remote mode or providing remote mode without a token fails at startup.
The worker applies one default-deny authentication gate to the document, bridge, media, and other endpoints,
apart from its narrow static-asset allowlist.

The runner supports TLS termination through Tailscale or an explicit proxy mode. An exposed runner or worker
without TLS is rejected. See [tls-on-the-runner.md](tls-on-the-runner.md).

IDE-MCP, the hook bridge, and language-server processes remain loopback/local to the worker. Only the
authenticated host message bus crosses the network.

## Handshake and reconnect

Every WebSocket open starts a fresh `connection.hello` request. Until hello returns:

- the connection is not online;
- session envelopes are buffered by exact address;
- no buffered envelope enters a `ClientSession`.

Hello replaces the authoritative catalog. Buffered traffic is released only for addresses present in that
catalog; old incarnations are discarded. Each live session then receives `lifecycle.sync`, which publishes
its editor, LSP, terminal/agent, review, status, file-index, git, and related snapshots.

A socket drop:

- rejects outstanding host and session requests;
- aborts inbound page handlers;
- leaves the catalog and owned client state available for rendering as disconnected state;
- starts transport reconnect with visible status.

The page checks for a dead socket because the browser can miss a close event during sleep. Each attempt has
thirty seconds to resolve its endpoint, open, and get hello answered. After hello, the page pings every ten
seconds and when it becomes visible. The worker echoes `{"$weaviePing":0}` ahead of queued messages, even
while hello is pending. An unanswered ping gets one second of grace at the next check, or another heartbeat
interval if an upload is draining.

When the browser reports the network is back, each connection checks for progress. The same check runs on
return to a page hidden for at least ten seconds if the backend has made no progress in the last ten seconds.
Starting a lookup does not count as progress. Repeated signals check for a closed socket without resetting
the deadline. A pending retry starts immediately. An open socket reuses any outstanding ping. If two seconds
and one second of grace pass without endpoint resolution, socket open, hello or a ping echo, the page retires
the attempt and retries immediately. A ping queued behind an upload or bytes still queued at either check
leave the ordinary deadlines in charge. Earlier deadlines still apply, and only hello restores online status.

Arbitrary mutations are never replayed. If a request lost the connection before its response, the caller
gets a transport failure. Snapshot sync restores durable state after the next hello.

## Multi-page behavior

The headless transport supports multiple physical peers. Events broadcast; responses are unicast by
`(peer, requestId)`. Each exact session may have one attached presentation peer for transient browser actions.
A later attach displaces the previous view and cancels its outstanding view requests.

That view binding is not a collaborative-editor protocol or an input authorization lease. Durable state and
session messages remain owner-addressed. True simultaneous collaborative editing would require its own
authoritative-buffer and input-arbitration design.

## Browser preview of a worktree

`Weavie.WorktreeServe` runs the current checkout as a temporary browser-accessible Weavie without involving the
installed, auto-updating runner:

```bash
dotnet run --project tools/Weavie.WorktreeServe
```

The tool downloads and verifies the repo-pinned Node.js release into the user cache when needed, installs the pinned
web dependencies, publishes the current web and Headless sources together, launches one direct `Weavie.Headless` on
an OS-assigned loopback port, and exposes it through a foreground Tailscale Serve process. It prints one
`https://…/index.html#token=…` URL; opening that link exchanges the fragment token for the normal host-only cookie
and immediately removes the token from browser history.

The public HTTPS port defaults to `10000`, the tailnet's preview port; `--https-port <port>` selects another port
the tailnet permits, except for `443`, which is always reserved for the runner. The loopback port remains
random. The launcher refuses an occupied Tailscale port, holds an exclusive per-port lock, and never runs
`tailscale serve off` or `reset`. Its foreground Serve route belongs to its exact CLI process and disappears with
it, leaving the runner's routes untouched.

The current checkout selects the production session to preview, while Headless opens the repository's primary
worktree so its workspace identity and session catalog match the installed runner. Before each launch, the tool
strictly reads production state and projects its safe configuration into a per-source-checkout `WEAVIE_ROOT` under
`~/.weavie-previews/worktree-serve`. The exact matching session keeps its label, editor state, and agent provider and
is the only production session marked loaded. Other production sessions remain visible but unloaded. A missing
session, duplicate path match, malformed state document, or unavailable provider fails the launch rather than
choosing a default provider. To run the preview's copy of the session with a different installed agent, pass
`--agent <provider id>` (for example `--agent claude`); production state is never changed.

The projection includes global and workspace settings, keybindings, themes, ACP controls, and independently copied
ACP launch recipes and binary packages. It deliberately excludes agent conversation associations, Codex and Claude
conversation stores, the production worktree registry, remote-agent credentials, logs, scratch data, and internals.
Normal process credentials remain those of the remote user account through `HOME`, `CODEX_HOME`, and
`CLAUDE_CONFIG_DIR`; the tool does not copy or synthesize credentials. Preview-created sessions and worktrees stay in
the preview store and remain reusable, while refreshed production-derived metadata can never overwrite the runner's
store. Every preview root carries an ownership marker, and the launcher accepts only a new empty directory or a root
it previously claimed. It also rejects overlap in either direction with the production store, source checkout, or
served workspace. A state-root lock prevents two preview hosts from mutating it concurrently. To choose another
persistent preview-only root, pass:

```bash
dotnet run --project tools/Weavie.WorktreeServe -- --state-root ~/.weavie-preview
```

`--workspace <path>` selects a different checkout and its exact production session while still building Weavie from
the current source checkout. Preview state isolation does not make repository files read-only: edits and git actions
still operate on the selected repository and its worktrees. Ctrl+C stops the foreground Serve route before stopping
Headless and removing generated build files.

## Durability boundary

Loaded sessions and their processes live on the worker independently of which page is selected. A reconnect
to the same running worker recovers state from those live owners.

Worker restart restores only persisted state:

- worktrees and the loaded-slot overlay;
- provider conversation state supported by the agent runtime;
- per-slot editor-session persistence and session-owned backend state explicitly stored on disk;
- configured terminal scrollback policy.

Foreground processes and other in-memory work cannot survive their worker process ending. This architecture
does not claim process resurrection.

## Required coverage

- catalogs from multiple hosts coexist;
- messages from every host reach only their owning `HostConnection` and `ClientSession`;
- cross-host selection publishes exact detach/attach without rerouting domain traffic;
- remote background completion produces attention;
- a delayed file/LSP response cannot repaint another session;
- a socket drop rejects pending requests;
- reconnect waits for hello, validates incarnations, then syncs sessions;
- two peers using the same textual request id receive only their own response;
- exposed unauthenticated or non-TLS configurations fail closed.

See [session-message-bus.md](session-message-bus.md) and
[host-core-unification.md](host-core-unification.md).
