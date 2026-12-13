# Connector command: build design

Status: built. Layer 3 of the [brief](brief.md), built with the [armed scripts design](design.md).
Written from reading the code, plus measurements against the real Claude adapter. Items marked **Open** are the
user's to decide.

## Shape

One registry tool, `callConnector`, runs one connector (MCP) tool call through a small-model helper agent and
returns the tool's own result with the real token counts and cost. A host-wide service owns one warm helper; each
call forks it, approves exactly the asked-for call, takes the result from the stream, and cancels the turn.

```mermaid
sequenceDiagram
    participant S as Script (weavie CLI)
    participant M as McpServer
    participant C as ConnectorCalls
    participant H as AcpConnectorHelper
    participant A as Helper agent
    S->>M: callConnector
    M->>C: CallAsync(request, ct)
    C->>H: helper for the current settings
    H->>A: session/fork
    H->>A: set model, effort, fast mode, gate mode
    loop until connected or the deadline
        H->>A: connector status (no model)
    end
    H->>A: session/prompt
    A-->>H: request_permission (tool, input)
    H-->>A: allow once if tool and input match, else reject
    A-->>H: tool result on the stream
    H->>A: session/cancel
    A-->>H: prompt result with usage
    H->>A: session/close
    C-->>M: outcome
    M-->>S: JSON result; usage logged on the script's call
```

## Tool contract

`callConnector`, every argument required:

| Argument | Type | Meaning |
|---|---|---|
| `tool` | string | The tool's full name as the helper agent names it, e.g. `mcp__claude_ai_Claude_Docs__guide` |
| `arguments` | object | Passed as given |
| `timeLimitSeconds` | integer | The caller's deadline for the whole call: connecting and the turn |

The result is one JSON text, so `weavie call callConnector … | jq -r .result` works:

```json
{ "result": "<the tool's text>", "otherContent": 0,
  "usage": { "inputTokens": 2, "outputTokens": 73, "cachedReadTokens": 27532, "cachedWriteTokens": 0, "totalTokens": 27607 },
  "cost": { "amount": 0.00031, "currency": "USD" }, "provider": "claude-acp", "model": "haiku", "cold": false, "ms": 1503 }
```

`cost` is null for an agent that reports none. `cold` is true when the call built the helper or was the tool's
first call in it.

| Case | Error text | Tokens |
|---|---|---|
| Terminal provider | "inference.defaultProvider is 'claude', the terminal agent, which cannot fork. Set it to an ACP agent." | none |
| Provider unknown or unavailable | `InferenceService.Resolve`'s text (`InferenceService.cs:44-58`) | none |
| Agent lacks fork, close or a status check | "Connector calls through {Name} are not supported: it has no {…}." | none |
| Agent needs sign-in; profile refused | the existing texts | none |
| Connector needs sign-in, failed or is disabled | "Connector '{server}' {needs sign-in / failed: {error} / is disabled} in {Name}." | none |
| No listed connector serves the tool at the limit | "No connector serves '{tool}' after {n} s. Connected: a, b." | none |
| The mode did not take | "{Name} reports mode '{mode}' after Weavie set '{gate}', so it would not ask before each tool; nothing was called." | none |
| The helper started a tool Weavie did not allow | "The helper agent started {title}, which Weavie did not allow; Weavie cancelled the call." | one turn |
| Still connecting at the limit | "Connector '{server}' was still connecting after {n} s." | none |
| The model called no tool | "The helper model did not call the tool: {reply}" | one turn |
| The model tried another tool or other input | "The helper model tried {title} with different {tool / arguments}; Weavie refused it." | one turn |
| The tool returned an error | the tool's own text | one turn |
| The helper process exited | "{Name} exited during the call", with its last error output | unknown |

An error after a turn ends with its usage, and usage is recorded on the call either way.

Scripts and agents may both call it. An agent calling it once before arming a script is the cheap way to check the
arguments and see the result's shape.

`listConnectors` takes one required argument, `timeLimitSeconds`, the deadline for starting the helper and reading its
status; past it the call fails with "Listing the connectors passed its {n} s limit.", so no listing keeps a helper in
use past its deadline.

## Ownership and lifecycle

- **Owner.** `ConnectorCalls` in Core, host-wide, held in `HostServices` beside `AgentConsultation`
  (`HostServices.cs:171`). It holds at most one helper, keyed by provider, model, effort and fast mode.
- **Why host-wide.** The helper runs outside every repository and its connectors are the user's, so it holds no
  session or repository state. A helper per session would multiply the setup and the idle processes.
- **Consequence.** Connectors defined in a repository's `.mcp.json` are out of reach.
- **Folder.** `WeaviePaths.ConnectorHelperFolder(providerId)`, an empty folder under `~/.weavie`.
- **Agent and model.** `inference.defaultProvider`, `inference.model`, `inference.effort`, `inference.fastMode`,
  read on every call as `InferenceService` reads them (`InferenceService.cs:116-121`).

| Event | Effect |
|---|---|
| First call | Built: start, initialize, `session/new`, apply the profile |
| The settings differ on a call | A new helper; the old one is disposed when its last call returns |
| Idle past the agent's cache lifetime (one hour for Claude) | Retired; the next call is cold |
| Its last call gave up before the helper started | Retired; the next call starts a new one |
| The adapter cannot launch | Waiting calls fail with its error output; the next call rebuilds it |
| The adapter crashes | Calls in flight fail; the helper is dropped; the next call rebuilds it |
| Session unload, Stop, a script's time limit | Only that caller's calls are cancelled |
| Drain or host dispose | The process tree is killed |

- **Process supervision.** The helper uses `AcpJsonRpcConnection`, which is already supervised with
  `RestartPolicy.Never` (`AcpJsonRpcConnection.cs:49-59`). A rebuild happens only when a call asks for one, so a
  crash-looping adapter cannot spend tokens with no caller.
- **Drain.** `DrainHolds` reads session status and shells (`HostCore.Drain.cs:148-178`), so the helper never holds
  an update.

## The call

- **First call for a tool** runs in the base session itself, alone, and returns `cold: true`. Later calls fork.
  There is no made-up warm-up call, because a call with invented arguments could have side effects.
- **Readiness.** `IConnectorDialect.StatusAsync(session, ct)` lists the connectors with no model; shared code picks
  the one whose tool prefix the tool starts with.
  Shared code polls it every 100 ms until connected, a final state, or the caller's deadline. A claude.ai connector
  is listed only once the agent has fetched it, so a tool no listed connector serves is also waited for until the
  deadline.
- **Prompt.** Weavie serializes the arguments: "Call the tool `{tool}` exactly once with exactly the JSON input
  below, copied verbatim. Call no other tool. When it returns, reply DONE." followed by the input.
- **Check.** At the permission request, `dialect.ToolName(toolCall)` (Claude: `_meta.claudeCode.toolName`) equal to
  the tool, structural equality of `rawInput` with the asked-for arguments, and a non-empty `toolCallId`. The first
  match is allowed once; anything else is rejected. The tool has not run yet.
- **Stream guard.** Every tool call on the turn's stream is checked. The asked-for tool may announce itself before
  its permission request, and the agent's own tool lookup (Claude: `ToolSearch`, which needs no approval) may run
  under the non-empty id it was announced with: every update under an id the agent announced as its lookup is that
  lookup.
  Any other tool call, or the asked-for tool running under an id Weavie did not allow, fails the call and cancels
  the turn at once.
- **Result.** The completed tool update's content. A failed status is the tool-error case.
- **Cancel.** A fork's turn gets `session/cancel` as soon as the result is captured, then `session/close`, which the
  call does not wait for. The base's turn runs to its end (see Measured); with the settings and the stream guard,
  nothing it could go on to run is allowed.

## Permissions

- `AcpPermissionOptions.Reject` is lifted from the consult client (`AcpConsultClient.cs:137-143`);
  `AllowOnce` picks the option of kind `allow_once` and nothing else.
- `allow_always` is never chosen: it could save a rule in the user's agent settings. With no `allow_once` on
  offer the request is answered cancelled and the call fails.
- Filesystem, terminal and question requests are refused, as in a consult.
- **No user rules.** Every session, the base and each fork, opens with `IConnectorDialect.SessionMeta()`. Claude's is
  `_meta.claudeCode.options.settingSources: []`, so no allow rule in the user's settings files approves a tool
  without asking; claude.ai connectors come from the account and still load. The adapter reads a fork's `_meta`
  from the fork request.
- **Gate mode.** `IConnectorDialect.GateModeId` (Claude: `default`) is set on the base and on every fork, and the mode
  the response reports is checked before any prompt. In any other mode no request arrives and a wrong call would
  already have run.

## Concurrency

- Forks run in parallel, with no queue.
- The base has one gate: a turn in the base holds it, and a fork holds it while the agent copies the base, so no fork
  copies a half-written conversation. A tool's first call waits for its connector holding the gate only for each
  status read, so a connector that never comes holds no other call. Every wait on it, and every open, profile and
  fork request, ends at the caller's deadline.
- The connection opens one session at a time, so a fork the agent has not answered when the call gives up, at its
  deadline or its caller's cancellation, retires the helper and the next call builds a new one; the fork is closed once it settles. An open that fails leaves no
  endpoint behind.
- A base prompt the caller gave up on keeps the base, and its traffic, until the agent answers it, so none of it
  reaches the next turn. One the agent has not answered when its caller gives up retires the helper: the next call
  builds a new one, and the old one is killed once its last call, each bounded by its deadline, returns.
- A turn stops admitting permission requests once it is cancelled, refuses one, or has its result, and the instant its
  deadline fires, before anything awaiting it resumes. Every later request is rejected and is a refusal, and a
  refusal fails the call even when the allowed call succeeded.
- The cancel at the deadline is sent without waiting for it, so an agent that stopped reading never holds the caller.
- Cancelling the registry call (Stop, the script's time limit, a disconnect) cancels and closes that fork.
- A closed session leaves only its id on the connection, so late traffic for it is dropped, and the agent may never
  bind that id again.

## Components

| File | Change |
|---|---|
| `Weavie.AgentClientProtocol/AcpProfile.cs` | Takes an `IAcpSessionRequests` so the profile (model, effort, fast mode) applies to an endpoint as well as a transient connection |
| `Weavie.AgentClientProtocol/AcpUsage.cs` | `ReadUsage` moved from `AcpInferenceClient.cs:122-135`, with cache-written tokens and cost |
| `Weavie.Core/Inference/InferenceUsage` | Gains `CachedWriteTokens` |
| `Weavie.AgentClientProtocol/AcpPermissionOptions.cs` | Shared by consult and the helper |
| `Weavie.Core/Connectors/ConnectorCall.cs` | `ConnectorCallRequest`, `ConnectorCallOutcome`, `ConnectorCost` |
| `Weavie.Core/Connectors/ConnectorCalls.cs` | Settings to provider, helper ownership, retirement |
| `Weavie.Core/Connectors/IConnectorHelperProvider.cs` | `OpenConnectorHelper(profile, folder, time)`; `IConnectorHelper.CallAsync(request, ct)` |
| `Weavie.AgentClientProtocol/AcpConnectorHelper.cs` | Connection, base endpoint, base gate, idle time |
| `Weavie.AgentClientProtocol/AcpConnectorTurn.cs` | One call: permission, stream, check, usage |
| `Weavie.AgentClientProtocol/IConnectorDialect.cs`, `ClaudeConnectorDialect.cs` | What differs per agent |
| `Weavie.Core/Mcp/McpServer.ConnectorTools.cs` | The tool and its schema |

`AcpAgentProvider` implements `IConnectorHelperProvider`. The terminal Claude provider does not, which is what
produces its error.

## Per agent

| Dialect member | Claude | Others |
|---|---|---|
| Session shape | fork per call | a kept session replaced past a size is allowed by the interface and not built |
| Cost | from the usage update | null |
| Readiness, tool matching, gate mode, cache lifetime | implemented | absent means "not supported" |

Only the Claude dialect ships. A Codex one waits for a measured Codex connector call.

## Usage

- `ScriptCall` gains usage: the four token counts, cost or null, and the model.
- In the script tab each call row reads "27.5k cached · 73 out · $0.0003", tokens alone when there is no cost. The
  run header shows a total computed from its calls.

## Measured

claude-agent-acp 0.113.0, Haiku 5.5, effort low, helper mode `default`, empty folder.

| Call | Ended | Read from cache | Written | Cost (USD) | Seconds |
|---|---|---|---|---|---|
| Base, first call | finished | 49,987 | 26,512 | 0.0061 | 4.1 |
| Fork, turn left to finish | finished | 54,044 | 1,307 | 0.00085 | 2.1 |
| Fork, cancelled at the result | cancelled | 27,532 | 0 | 0.00031 | 1.5 |

Through `ConnectorCalls`' helper with no user settings sources and the stream guard, same adapter and profile,
`mcp__claude_ai_Claude_Docs__guide {"items":["refusal.unknown"]}`; each call raised a permission request:

| Call | Ended | Read from cache | Written | Cost (USD) | Seconds |
|---|---|---|---|---|---|
| Base, first call | finished | 47,411 | 18,869 | 0.0045 | 4.0 |
| Fork | cancelled | 33,251 | 1,118 | 0.00059 | 1.9 |
| Fork | cancelled | 33,251 | 930 | 0.00056 | 2.3 |

With the base also cancelled at its result, the first fork wrote 19,831 tokens ($0.0041) and the second read them
($0.0006), so the base runs to its end.

Before, with the user's settings:

| Call | Ended | Read from cache | Written | Cost (USD) | Seconds |
|---|---|---|---|---|---|
| Base, first call | finished | 58,941 | 30,419 | 0.0069 | 3.4 |
| Fork | cancelled | 44,810 | 968 | 0.00068 | 2.0 |
| Fork | cancelled | 44,810 | 1,145 | 0.00071 | 2.4 |
| Fork of a base cancelled at its result | cancelled | 14,391 | 31,412 | 0.0065 | 2.0 |

- In `default` mode every connector call raised a permission request with the tool's exact input and the options
  `allow_once`, `allow_always`, `reject_once`.
- The request's title is "claude_ai_Claude_Docs: guide", not the tool's full name, so matching is the dialect's.
- A cancelled turn still returned usage and cost.
- `session/close` ended the fork's process.

## Tests

| Where | Proves |
|---|---|
| FakeAcp `ConnectorFake.cs` | Fork and close; a fork resets the model; a status that connects after N polls, needs sign-in, fails, or is disabled; a prompt before connected fails; a tool with input and content; wrong input, wrong tool, no tool, tool error; usage with cost |
| ACP | Profile set on every fork; the readiness wait and its deadline; allow-once only for a match; cancel closes the fork; parallel forks; the base gate |
| Core | The terminal provider error; a settings change retires the helper; idle retirement with fake time; rebuild after a crash |
| Hosting | Unload cancels only its own calls; a drain is not held with a helper alive |
| e2e `script-connector.spec.ts` | A script pipes `callConnector` into `updateBlock`; the tab shows usage and cost |

Re-check against the real adapter at each step: the status wording and server-to-tool name mapping, the option
kinds, usage after a cancel, and that close ends the fork's process.

## Build steps

These follow step 10 of the [armed scripts design](design.md).

11. `IAcpSessionRequests`, `AcpUsage`, `AcpPermissionOptions`; consult and inference move onto them.
12. Core `Connectors/` and its wiring in `HostServices`.
13. `AcpConnectorHelper`, `AcpConnectorTurn`, the Claude dialect, `ConnectorFake`.
14. `callConnector`, usage on `ScriptCall`, the tab row.
15. The e2e spec.
16. Docs: [ad-hoc-inference.md](../../concepts/ad-hoc-inference.md), [agent-consultation.md](../agent-consultation.md),
    [process-supervisor.md](../process-supervisor.md).

## Decided

| Topic | Decision |
|---|---|
| `inference.enabled` | Does not gate `callConnector`; the call is explicit and returns its cost |
| Finding tool names | A `listConnectors` tool, with a required `timeLimitSeconds`, returns each connector's state and tool prefix from the helper's status, with no model |
| The first call's result stays in the base | Accepted; every later fork reads it from cache |

## Not verified

- Codex: a connector call, the permission request, usage after a cancel, close.
- A small model copying large or unusual arguments. A mismatch is a refusal, never a wrong call.
- How an endpoint is opened on a new connection, the provider-catalog change hook, and how a grant exposes its
  caller kind were not read.
- The base's own agent process count fell after forks closed; whether the base stays resident was not checked.
- The stream guard against the real adapter: an unasked or pre-allowed tool is covered by the fake only. A built-in
  tool Claude Code runs with no request in `default` mode (a read-only one) could finish before the cancel lands.
