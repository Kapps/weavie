# Agent consultation

Status: built

## Purpose

A user talking to one agent can ask it to check with another configured agent by name, e.g. *"check with Astra"*.
When the Codex ACP agent is installed and advertises an `astra` model, the embedded agent resolves the name through
Weavie, starts a Codex ACP session with that model in the same worktree, and gets its final reply back.

The capability is two tools on the session's registry MCP server, so every provider that connects to the registry —
terminal Claude and every native ACP agent — can consult. Skills were rejected: they reach only Claude Code.

## Tools

- `listAgents` returns every registered provider with whether it can be consulted (and why not) and its cached model
  catalog: state (`ready`, `probing`, `failed`), the advertised model options, when and how the
  catalog was observed, and the failure detail when the last refresh failed.
- `consultAgent({provider, model, prompt})` runs one consult turn in the session's worktree and returns the consulted
  agent's final message. `model` may be omitted to keep the provider's default.

The embedded-agent instructions tell agents to call `listAgents` whenever the user names an agent or model they do
not recognize, then consult with the exact ids. Weavie never matches labels or guesses ids.

## Model catalog

`AgentModelCatalog` is the one owner of each consultable provider's model axis. A snapshot is replaced whole; a
failed refresh replaces a ready snapshot with the failure, so a stale list is never served as current.

Refresh triggers, and nothing else:

1. **Startup** — every consultable provider is probed in the background.
2. **Provider catalog change** — install, update, removal, or reload of ACP agents cancels in-flight probes, drops
   removed providers, and re-probes every consultable provider.
3. **Live sessions** — any ready control state published by a live session of that provider replaces its snapshot.
4. **Consults** — every consult that opened a session records the controls it saw, success or failure.

There is no timer. An unknown model name is resolved by the consult itself: it opens a live session, validates the
model against the controls advertised now, and records them — so a model released since the last probe is found
without a second process. A probe opens one throwaway session with no MCP servers and prompts nothing.

Each observation takes a number from one sequence; a probe result lands only when no newer observation has, so a
slow probe cannot overwrite a live session's report. Probes have no deadline: a hung probe stays visibly `probing`.

```mermaid
flowchart LR
  Start[Host startup] --> Probe
  Changed[Provider catalog changed] --> Probe
  Probe[Probe: initialize + session/new] --> Catalog[AgentModelCatalog]
  Live[Live session control state] --> Catalog
  Consult[consultAgent session] --> Catalog
  Catalog --> List[listAgents]
```

## Consult runtime

A consult is one transient ACP process, one session, and one prompt turn. `AcpTransientConnection` shares
initialize, open, configure, prompt, and chunk decoding with ad-hoc inference and headless conversations.
`AcpConsultClient` retains text after the last tool; inference retains all text for typed validation. Neither creates
a display ledger. Its lifetime is the MCP call: caller cancellation, the caller's disconnect, or session unload kills
the agent's process group. It is a transient one-shot and therefore not `ProcessSupervisor`-owned.

The consulted agent is read-only by construction as far as the protocol allows:

- Weavie advertises no filesystem or terminal capability and passes **no MCP servers**, so the consulted agent has
  no Weavie registry and cannot consult further. Recursion is impossible rather than checked.
- Every permission request is answered with the agent's own reject option (`AcpPermissionOptions.Reject`, shared
  with the [connector helper](token-free-waiting/connector.md)) and listed in the reply's footer.
- Every other agent request is refused.

The consulted agent still reads and searches with its own tools. A provider configured to act without asking can
still change files; Weavie does not guess provider mode ids to select a read-only mode.

The prompt is prefixed with consultation framing: the agent was consulted on the user's behalf, must not modify
files, and its final message is returned. The reply is the agent message text after the last tool call.

Failures are values surfaced to the calling agent as tool errors naming the cause: the provider is unknown,
unavailable, or not consultable; the agent could not start; it requires authentication; the model is not advertised
(listing what is); it stopped early; or it returned nothing.

Terminal Claude is listed but not consultable. Consulting Claude goes through the Claude ACP agent.

## Headless conversations

A workflow stage whose agent is on another provider than the session's is not a consult: it does the stage's work.
It runs as a headless conversation, `AgentConsultation.OpenHeadlessAsync`, on the same client and connection as a
consult with none of a consult's limits. See
[a stage on another provider](workflow-agent-selection.md#a-stage-on-another-provider).

| | Consult | Headless conversation |
| --- | --- | --- |
| Started by | an agent's `consultAgent` call | Weavie, for a stage visit |
| Turns | one | any number: each on its own process, the next continuing the agent's session by id (`session/resume`, else `session/load`) |
| Weavie's tools | none | the stage's registry grant, which neither lists nor allows `consultAgent`; pane tools are not listed, as nothing is bound to draw them |
| Prompt | framed as a consult | the stage's turn as written, with the stage block |
| Controls | the model | the user's saved values for that provider, then the stage's model and options |
| Permission requests | rejected | allowed while `agent.allowAllPermissions` is on, as in a visible conversation, except a mode switch; rejected and named otherwise |
| Ledger, card, replies | none | none |

`AcpHeadlessConversation` is an `IAgentConversation`, so its owner drives it like a visible one. It reports each
turn to the session's status, which holds an update restart while it works. A turn that fails ends the conversation
with the cause; its owner pauses and a later turn continues the agent's session in a new one. A load replays the
session's history, which the client drops before prompting.

## MCP call cancellation

Long tool calls own a per-call cancellation source, cancelled by:

- `notifications/cancelled` from the same client — scoped to its conversation grant and WebSocket connection, or its grant and `Mcp-Session-Id`, which
  the server issues on the HTTP `initialize` response;
- the calling connection closing;
- revocation of the calling conversation's grant or server disposal on session unload.

The stdio MCP proxy has no client-side request timeout: the caller's cancellation owns a tool call's lifetime.

A disconnect cancels on purpose, although the MCP spec says it need not: Weavie can't resume a stream, so nobody could
receive the result.

## Long consults

HTTP replies are event streams opened at once, and a running call with a progress token gets a progress event every
30 seconds. See [long tool calls](long-tool-calls/overview.md). That clears the limits a calling agent can be helped
past:

| Caller | Limit | Result |
|---|---|---|
| Claude over HTTP MCP | Response headers within 60 seconds | Cleared by the immediate reply |
| Claude over HTTP MCP | 5 minutes without progress | Cleared by progress events |
| Claude over HTTP MCP | About 28 hours per call | Not reached |
| Codex (`codex exec`) | 300 seconds per call, not extended by progress | Stays: the call fails and the consult is cancelled |
| Terminal Claude over WebSocket | None found | Not affected |

Real Claude (2.1.312) doesn't notice a stream closing, even with a TCP reset: it reports nothing until its 5-minute
limit, or about 5.5 minutes after a progress event. So every call Weavie ends itself over HTTP gets an answer, including a
tool that stops without being cancelled. When the user interrupts, Claude ends the turn at once and doesn't wait for the
stream.

Measured from a real native-pane Claude session: a consult with a stand-in target held for 6m41s returned its result,
and a real Astra review of two files took 1m47s.

## Deferred

- A live, visible card streaming a consulted or headless agent's work into the calling session.
- Routing a consulted or headless agent's permission requests to the user.
- Multi-turn consults, effort and fast-mode arguments, and image input on the `consultAgent` tool.
- Terminal Claude as a consult target.
