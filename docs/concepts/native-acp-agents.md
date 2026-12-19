# Native ACP agents

Weavie's native agent surface is one provider-neutral ACP client. Agents installed from the official ACP Registry
and user-defined ACP commands join the same provider catalog and use the same pane, controls, session persistence,
IDE context, MCP bridge, and status machine. The existing Claude terminal UI remains the separate `claude` provider.

## Runtime boundary

```mermaid
flowchart LR
  UI[Native agent pane] <--> Client[Weavie ACP client]
  Client <--> Agent[External ACP agent]
  Client <--> MCP[Session-scoped Weavie MCP server]
  Registry[Official ACP Registry] --> Distribution[Installed launch recipe]
  Distribution --> Agent
```

Weavie does not translate Codex, Claude Code, or another provider's private protocol. An ACP agent owns that
integration. This keeps provider churn outside Weavie and makes provider differences explicit through ACP
capabilities rather than provider-specific host branches.

Every ACP child is owned by `ProcessSupervisor` with `RestartPolicy.Never`. A launch failure or crash is a visible,
terminal session error. An explicit restart or a new submitted prompt reconnects the failed runtime; the
interrupted prompt is never resent. Reconnection preserves the conversation identity and fails visibly if the
agent cannot restore it. Only the user's new prompt and previously unsent submissions are delivered afterward.

## Registry distributions

The Manage ACP Agents command reads the current official index from
`https://cdn.agentclientprotocol.com/registry/v1/latest/registry.json`. An install records one exact launch recipe
under `~/.weavie/acp/installations.json`:

- `binary` downloads the current platform archive, verifies its SHA-256 digest, safely extracts it under
  `~/.weavie/acp/packages/`, and launches the declared binary;
- `npx` runs the user's `npm install --min-release-age=0` into its own directory under
  `~/.weavie/acp/packages/`, whose own `package.json` makes it npm's project root, so no workspace
  `package.json` (`devEngines`, `packageManager`) or project `.npmrc` can block or redirect it; user npm
  config still applies, and release-age policies do not delay installs and updates. The recipe launches the
  package's executable the way `npx` picks it, through its `#!` interpreter (normally `node`) or directly when
  it is a native binary, so no package resolution runs per session;
- `uvx` launches the registry's exact `uvx <package> ...` recipe.

Updating an installed provider leaves its running processes alone. `Restart Agent` resolves the latest installed
launch recipe and resumes the existing provider session through that new process.

Weavie ships no Node, npm, Python, uv, or uvx runtime. On Unix, executable lookup uses the child's PATH,
including the imported login-shell environment and launch-recipe overrides. If the selected runner is absent,
process launch fails visibly in the native pane. When an agent offers
multiple distributions, the user chooses one; Weavie does not silently change distribution kinds during install or
update.

Registry removal deletes the installed recipe. User-defined agents are independent and remain untouched.

A recorded installation this build can't launch (an older recipe format, an unknown field) does not take down the
catalog: it stays on disk verbatim and becomes an unavailable provider under its own id, with the reason, so its
sessions stay bound to it. Manage ACP Agents marks it "Needs reinstall"; reinstalling replaces it under the same id
and its sessions open again, and removing it follows the usual referenced-provider rule. A document-level failure
(unreadable JSON, wrong version, duplicate ids, an entry without an id) still makes ACP agents unavailable as a
whole, because no single agent can be named.

## Custom commands

User-defined ACP commands live at `~/.weavie/acp/custom.json`:
/
Commands may be absolute paths or PATH names. Parsing is strict: unknown fields, duplicate ids, malformed values,
and collisions with installed registry agents produce one unavailable ACP configuration provider with the exact
error. There is no preflight dependency probe or alternate executable lookup.

## ACP contract

The client speaks ACP protocol version 1 over strict JSON-RPC framing. It uses capabilities as advertised:

- `session/new`, plus load, resume, and close when supported;
- text, images, embedded editor guidance, and selection context when supported;
- dynamic modes, configuration options, and slash commands;
- permission, elicitation, filesystem, and terminal client requests;
- streaming messages and thoughts, structured tools, locations, diffs, plans, usage, and session metadata;
- cancellation, plus `_session/steering` when the agent advertises that extension;
- notices, native subagent sessions, and the AIR `asyncTasks` extension, rendered as subagent and workflow cards
  and a roster of background work (see [background work](../specs/background-work.md)).

Advertised slash commands retain their command identity through the web and host. ACP still invokes them through
standard `session/prompt`, but the request contains exactly one canonical text block and waits for the active turn
instead of using steering. This prevents embedded guidance, editor resources, or images from turning a command
such as `/compact` into model-directed prose. A command waiting for its own turn never holds back the queue behind
it: prompts submitted afterwards still steer the running turn. A steer the agent does not inject stays queued
for its own turn, ahead of everything else. When the agent refuses one (`failed`, as Codex answers during
`/compact`), nothing more steers into that turn. Everything still waiting is published to the
composer as the authoritative queue, so a deferred command or prompt is visible rather than silent.
Interrupt cancels the running turn while preserving accepted submissions: queued commands and prompts run
after cancellation settles, and pending steering responses retain their delivery ownership.

Weavie's bundled MCP prompts share one Core catalog with the MCP server and appear in the native slash menu
before the first turn. The host resolves the selected catalog identity and sends its instruction text through
ordinary ACP prompting, followed by any user-supplied details. The composer and transcript retain the short
invocation. These prompts wait for their own turn; they are never steered into ongoing work. Discovery does
not depend on the provider advertising MCP prompts or scanning skill directories. This covers Weavie's bundled
text prompts, not arbitrary external MCP prompt servers. Agents reach the same catalog entries through the
registry's `runPrompt` tool when the user asks for one in plain language.

`/btw /` or `/aside /` completes provider commands and MCP prompts for a side conversation. The same typed submission
executes through the side conversation's normal prompt path, validated against its own command catalog. Main-conversation
actions such as `/clear` are excluded from this nested command surface.

Agent blocks depend on one behaviour ACP does not oblige: the agent reports a Weavie tool's result on that call's
own row, in `content` or `rawOutput`. An agent that does not gets a notice instead of a block (see
[rich content](../specs/acp-rich-content/design.md)).

Unsupported optional capabilities stay absent from the UI; they do not create another session type. Malformed
advertised data or protocol output fails the exact agent generation visibly.

ACP's standard `plan` update is the agent's replaceable execution checklist, so Weavie renders it as progress
activity rather than an openable document. Weavie advertises the separate plan-document capability: explicit
`plan_update` notifications create or revise openable plan artifacts by provider plan id, while `plan_removed`
retracts them. File-backed plans are snapshotted when received and must resolve to a local file. Open editor
tabs follow the complete document's revisions; removed plans show an unavailable notice, including after reconnect.
A `switch_mode` permission that names a plan file is a plan review, answered from the editor rather than the pane.
Weavie advertises AIR `planFile`, so Claude names its plan file in `rawInput.planFilePath`: the host opens that real
file once as an editable buffer (setting `agent.planReview.autoOpen`) without taking focus, and a bar below the tab
shows the agent's options with the approval chords. Approving saves the buffer before answering, so the agent reads
the user's edit; the agent's own `plan_update` then records the approved plan, and its synthetic "plan file
released" call is not rendered. The pane card only offers **Open plan**. A mode switch without a plan file
(Codex's plan approval) stays an ordinary approval card.

Permission requests can introduce a tool identity before its execution notifications. The same tool state merges
both sources in receive order, while only execution notifications establish background activity. Mode-change
permissions (`switch_mode`), including plan implementation, always require a user choice even when automatic
tool approval is enabled.

Agents mirror one mode axis in both `configOptions` and the legacy `modes` block. The configuration option owns
that axis, because `session/set_config_option` is what writes it back; a legacy-only mode axis is written with
`session/set_mode`. A tool may also embed a terminal the agent runs itself, so an embedded terminal id that
Weavie never created carries no client-side output rather than failing the session.

The generic idle condition is the absence of a primary prompt and live ACP tool calls. A prompt response may arrive
while a tool remains active; the session stays Waiting until the tool completes. Runtime failure and explicit
restart terminalize partial content and active tools so stale work cannot appear live.

**Recreate with…** replaces a session's runtime with a fresh conversation using the selected provider,
including the current provider. It is available from the session context menu and command palette for both
the workspace checkout and worktrees. The confirmation explains that agent and shell work stops. The checkout,
edits, editor tabs, and session identity stay; the replacement has a new message-bus incarnation. Selecting a
previously used provider starts fresh too. The selected provider is saved for subsequent loads and restarts.

Runtime restart preserves the current ACP conversation and reconnects it on a new process. The Weavie-owned `/clear`
action is a different lifecycle: it clears the exact persisted association, resets the pane and local turn state,
and opens a new provider session with `session/new`. When the agent advertises `sessionCapabilities.close`, this
happens on the running process: the old session's prompt is cancelled and the session closed. An agent without
close is restarted instead, because only stopping its process stops the old session's work. Provider-owned
history is abandoned, not deleted.

**Rewind** (a prompt row's Rewind button, or `/rewind` and the palette for the latest prompt) continues from
just before a prompt and returns that prompt to the composer; files are untouched. It forks the primary with the
AIR fork point `_meta.jetbrains.air.fork = { version: 1, messageId }`, naming the last agent message before the
prompt (supported by claude-agent-acp ≥ 0.71.0 and codex-acp). ACP advertises no capability for the fork point,
so the fork opens as a staged conversation whose `session/load` replay must end at that message; otherwise the
rewind fails, the fork is closed, and the conversation is unchanged. The commit atomically replaces the journal and
continuation with the kept history, drops side conversations anchored at or after the prompt, and adopts the
loaded fork as the primary on the running process, closing the original session there. An agent without
`sessionCapabilities.close` restarts onto the fork instead. Rewinding the first prompt starts a fresh conversation
the same way `/clear` does. The original provider history is left intact.

Side conversations share the primary conversation's ACP process and run concurrently with one another and
the primary turn. Each `/aside` or `/btw` immediately creates its own card and runtime; replies enter that runtime's
submission queue. Collapsible cards retain independent drafts and history expansion. Interrupt stops the
primary while it has work, otherwise all active side conversations.
Every side prompt carries a scope reminder in plain text, independent of embedded-context support.
Inherited history supplies background; only requests made in the side conversation assign it work.
The side agent is instructed to complete that work, report its result, and stop without resuming the
primary agent's unfinished tasks or workflows.
`/aside` always opens a new provider session with no parent history or automatic editor selection. Explicit attachments travel with the question.
Before the primary has any turns, `/btw` also starts with `session/new`: there is no history to fork,
and providers may not have created a transcript yet. Otherwise, the fork is loaded on the connection that
created it: transferring it to another process can conflict with the provider's existing transcript writer.
Each conversation owns a session endpoint bound to its provider identity and process generation. Endpoints
address outgoing operations; callers cannot supply a session id. The connection dispatches incoming messages
to the registered endpoint, including request-scoped elicitation through its originating request owner.
The connection serializes only `session/new` and `session/fork` identity handshakes, assigning early
unknown-session messages to the endpoint that owns that opening request. Authentication waits, loads, and
prompts do not hold this opening gate. The conversation owns its fork from startup.
Retired endpoints reject requests and discard late updates until their generation ends. Closing a side conversation leaves the connection running;
an unrecoverable runtime failure stops the shared process so failed work cannot continue invisibly.
An explicit process restart interrupts side work.

**Only the current conversation can own live work.** Provider load replays are excluded from the pane and
activity tracking. Weavie restores its own display journal and explicitly cancels work owned by the previous
process. A reply reopens the saved child by its exact provider session ID. If the new process supports neither load nor
resume, Weavie closes the saved side cards. Their transcripts remain readable.

Elicitation is an explicit trust boundary. Form and URL cards support accept, decline, and cancel; browser flows
require absolute HTTP(S) URLs. Password fields and unsafe URL schemes are rejected visibly. Permissions default to
the strongest allow choice the agent advertises; provider sandboxing remains provider-owned.

### Usage windows

`usage_update` carries only context-window `used`/`size`. Usage windows — the 5-hour and weekly quotas — are a
vendor extension: Claude's adapter attaches `_meta["_claude/rateLimit"]` to that same update, one window per
event, so Weavie accumulates them by window id. Utilization arrives as a 0-1 fraction and only once a warning
threshold is crossed, so a window renders its status and reset time even with no percentage. Codex's adapter
reports no window over the protocol at all — it renders them as markdown inside its `/status` reply — so its
sessions show the context circle alone until it exposes structured data.

### Replies

An agent message the agent stopped on is a reply; one it wrote before going on to more work is a progress note.
The conversation marks a reply `Final` on its completed row. With `agent.progressDisplay` `folded` (the default)
the pane folds each turn's work behind one line: its tool calls, thoughts, progress notes and settled approvals.
The line sits above the first reply or pending request after that work; with none, it is a running turn's last
row and stays by the work of a stopped one. It counts the work, names the latest step while the turn runs, and
opens to show it in order. A turn still shows what the user sent, blocks, cards, notices, questions, pending
requests, every final reply, and the reply being written until work follows it. After a steer, the first thought
and all subsequent agent messages in the turn stay visible. Accepting a form also keeps subsequent agent messages
visible from the moment of acceptance in that conversation. A later message can answer the steer after a progress
note and a tool call, and Claude can answer in a thought alone. `all` shows every row. Four things mark a
stop:

- The end of a prompt turn and the start of the next, for every agent: the last agent message before each is
  final.
- Claude's adapter ends each model cycle with a `usage_update` carrying `_meta["_claude/origin"]` (who started
  the cycle: `human`, or `task-notification` for a background wake-up). The last agent message since the
  previous stop is final, inside an open turn and after it.
- Codex's adapter tags every `agent_message_chunk` with `_meta.jetbrains.air.phase`; `final_answer` is final.
- A message with no phase tag, followed by a thought or message with another `messageId` and no tool call
  between, ended a model response and is final. A stop hook that blocks (as `/goal` does) sends Claude back to
  work with no cycle end, so this is that stop's only trace. A response after a blocked stop that starts with a
  tool call leaves none, and the message before it stays a progress note.

A message whose row already completed, because a tool call followed it, is marked by publishing that row again.

## Persistence

Weavie owns the displayed transcript in the private `acp-conversations.db` SQLite database. Each display event
commits with the exact conversation identity and local turn/plan state before publication. The ACP agent
continues owning model context. Reopen restores Weavie's display and resumes the saved provider session;
load-only adapters replay for setup, but their history does not replace the display.

BTW identities, anchors, and independent continuation state survive unload. Reply resumes the saved child,
including its original fork context and prior exchanges. Provider failures leave the saved display readable
and fail continuation visibly. Storage failures stop submissions and surface an error. Existing provider-only
history and activity performed outside Weavie are not imported.

Live content visibility follows ACP's [`annotations.audience`](https://agentclientprotocol.com/protocol/v1/schema#annotations).
Weavie marks injected guidance and editor selections as assistant-only content. No XML tags or resource URIs
are classified during rendering or reload. See [native pane persistence](../specs/agent-pane-persistence.md)
for storage, recovery, and transport ownership.

There is no legacy Codex wire, bundled private-provider adapter, protocol negotiation, or migration branch. Host
and web protocol changes move together.
