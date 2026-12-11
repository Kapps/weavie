# Session and workflow usage in the agent panel

A session owns one durable account of model work. Each operation records who started it and what the common provider interface reported. The stage header reads the projection for its visit. The status line reads the projection for the session. Opening either surface uses local data and consumes no model tokens.

## Interaction

| Surface | Presentation |
| --- | --- |
| Stage header | Keep the name, outcome, pass and elapsed time. Hover, tap or keyboard-focus the duration for a preview titled with the stage name on one line, cut to fit, beside its elapsed time. Folded, open and sticky copies use the same visit key. A group summarizes its subtree. |
| Stage preview | Lead with tokens and estimated API cost, then input and output, cache reads and writes, and model request count where reported. Include fresh input and reasoning as subsets when known. Follow with timing when a visit has more than one state. End with one footnote naming the work whose usage was not reported. |
| Disclosure | Clicking or pressing Enter folds the transcript as usual. Expansion adds no usage panel. Opening a preview preserves focus, selection, fold state and scroll anchor. |
| Session indicator | Hover or focus the status-line usage indicator. Show the session figures, each workflow run, work outside workflows and unresolved ownership, and end with the same footnote. Keep context occupancy and quota windows separately labeled. Enable the indicator when session accounting exists even without context-window data. |

Use the existing anchored usage-tooltip pattern. Keep it within the viewport and open while the pointer moves into it. Dismiss on leaving the anchor and preview, focus departure, Escape, session change or removal of the anchor. Update values in place. Give the duration its own focusable button and accessible description in each mounted header. A skipped visit displays “Usage” in the duration position. The stage disclosure has a separate target for folding. Preserve effective shortcut hints. A synthetic decision row does not create another visit.

**Labels describe the evidence.** A complete report reads “18,400”. A lower bound reads “18,400” with a small, faded superscript asterisk that hangs right of the number, so digits line up with or without one; the popup’s last line, “* Not reported: …”, names the work that did not report. “Pending” can accompany a verified lower bound. Display a bound at full precision or round down. An interim estimate that can decrease is provisional. With no verifiable contribution, the headline tokens or cost show “Unavailable”; a breakdown row with no data is omitted. A reported zero remains zero. Put “Estimated API cost” beside every monetary estimate. A partial cost reads “$0.28” with the asterisk, cut to cents and never rounded up; it bounds the estimate, not the bill.

## Data flow and ownership

```mermaid
flowchart LR
    A[Session or workflow dispatch] --> B[Admit operation with immutable owner]
    B --> C[Agent or model-backed helper]
    C --> D[Normalize receipt or record missing coverage]
    B --> L[(Session usage records)]
    D --> L
    V[Visit and tool transitions] --> L
    L --> P[Core totals and coverage]
    P --> S[Session message bus]
    S --> H[Stage duration hover or focus]
    S --> I[Session status line]
```

Bind a Core accounting handle to the stable workspace and Weavie session IDs at host session construction. Pass an operation handle with the work. Add session-keyed SQLite tables using the Core transactional store infrastructure. Keep accounting independent of the display journal so rewind, provider changes and unload preserve work already incurred. Session deletion removes its accounting. Child conversations, including transient providers, write through their originating session handle.

| Durable fact | Identity and contents |
| --- | --- |
| Operation | Attempt ID, causal parent, owner (run and visit, run only, outside workflows, or unresolved), conversation, kind, timestamps and lifecycle. Reuse a submission ID where it uniquely identifies dispatch. Each newly dispatched retry has a new attempt ID. |
| Observation | Operation ID, source identity and scope, interim/final/cumulative semantics, explicit total, known token components, actual provider/model, optional request identity or count, estimate and currency, and evidence of inclusion. Store numeric facts and ownership metadata only. |
| Visit | Existing run/visit/parent IDs, stage, task and pass, with timestamped state changes and close. Capture the predecessor or decision reason at the transition. |
| Timing | Source, kind, owner, and observed start/end or reported duration. Associate tool execution with a scoped tool ID. Replay must preserve observation times. |

Persist the attempt before dispatch. Commit receipts before publishing projections. Duplicate deliveries with the same identity are idempotent. A final replaces its interim reading. An older interim cannot supersede a final. Conflicting finals without ordering evidence leave coverage unresolved. Serialize updates per session and invalidate only affected scopes. Surface persistence failures in the panel. Existing sessions with uninstrumented work have incomplete lifetime coverage even when new turns supply receipts.

### Capture at the source

| Path | Ownership and evidence |
| --- | --- |
| Native ACP prompt | Carry the submission into prompt delivery. WorkflowKickoffTurns already supplies run, visit and purpose. Capture optional prompt-result usage before processing the stop reason. Preserve evidence from failed and cancelled attempts. |
| Ordinary turn or side conversation | A reply directed into a stage-owned conversation takes its captured visit. An independent side turn belongs outside workflows. Keep run-only attribution when a visit is unknown. Visual placement of a transcript row cannot establish ownership. |
| Fork, subagent or background task | Bind the child at creation or adoption to the initiating operation. Correlate later updates by scoped child identity. Inherited prompt history has no new charge until used. Retain the distinction between parent-inclusive and independently reported child work. |
| Consult, headless stage, connector or other inference | Capture the caller at tool admission or stage dispatch and retain the handle across provider changes, cancellation and visit retirement. A shared connector helper takes a per-call owner. Reading a consult result belongs to the consuming turn. |
| Workflow decision | Attach run, visit and decision attempt to the engine’s request. Record the existing inference receipt in the Core decider for every outcome that supplies one. |
| Other tools | A local action alone supplies no model request. Flag independent model work whose usage cannot be verified. Future model-backed Weavie operations use the same admission and receipt boundary. Opaque external work limits the completeness claim to the scope the provider covers. |

## Accounting

Extend the shared Core usage value with nullable counters and an explicit total. Normalize common ACP fields and existing operation receipts at their readers. Preserve each source contract’s input semantics. An inclusive input count splits into fresh input and reported cache subsets. A source with disjoint components allows inclusive input to be derived only when all necessary components are known. Prefer the provider total for its declared scope. For 800 input including 300 cached and 200 output including 50 reasoning, total usage is 1,000. Unknown semantics leave the affected breakdown unavailable. Count distinct model-request identities or an explicitly reported request count. Agent turns and tool calls retain their own counts.

For each metric, sum a set of demonstrably disjoint contributions. An inclusive parent receipt covers the children within its declared scope. Their rows explain the parent. A review reporting 1,400 including its child and a separate 250-token consult gives 1,650, as do a 1,000-token direct review, 400-token child and 250-token consult. If overlap is unknown, keep the source figures separately labeled and withhold their sum. A verified disjoint subset can still give a lower bound. Rank incomplete contributions by their known amounts and show coverage. Tokens, components, model split, request count and cost each carry independent coverage. A complete session can have an unresolved visit split.

Store estimates as decimals with their units. Difference cumulative readings only for the same provider scope and currency across a known continuous baseline, when ownership of the interval is established. Reuse a saved baseline across restart only when the protocol can establish uninterrupted ownership of its interval. The current ACP client starts a new baseline on reopen. An inherited balance, a reset, a gap in reporting or concurrent background work also breaks attribution. USD 0.12 followed by USD 0.17 gives a USD 0.05 estimate under those conditions. Keep credits in credits. For overlapping amounts or incompatible units, display individually supported estimates and leave combined cost unavailable; for missing prices, show the priced sum as a lower bound. Use common reports and existing Weavie receipts throughout, without local price tables, vendor transcripts or a protocol upgrade.

### Evidence available through the shared dispatch path

All host-issued ACP prompts, including connector commands, use the same metered send. Direct inference and decision providers enter the same Core dispatch boundary. An operation forwarding to a metered transport contributes its transport receipts once. New callers of these services inherit the session and initiating visit through their execution context.

An ACP prompt result’s `usage` is that turn’s foreground usage, per the protocol (“not cumulative for the session”), for every prompt including the first after a fork or resume. Cost readings are cumulative and attribute only over a known baseline. A subagent’s model work is outside its parent turn’s usage. ACP context occupancy, quota percentages and turn count cannot establish model consumption or the number of model requests. [ACP end-turn usage proposal](https://agentclientprotocol.com/rfds/end-turn-token-usage)

A tool call spends no model tokens of its own; a subagent with no usage report is a named gap. The panel identifies observed gaps, shows reported portions and keeps prices in their original currency. Deterministic provider fixtures exercise the arithmetic, attribution and reopening behavior. Provider billing reconciliation requires an independent billing source with matching scope.

### Timing in the preview

Measure elapsed wall time from visit entry to exit. Record observed working, waiting and unknown state intervals and the blocking reason, including while awaiting a decision. A gap across an outage stays unclassified unless recoverable timestamps cover it. A parent’s elapsed time spans its own boundaries regardless of how many children ran concurrently.

For **Tools active**, union observed in-progress intervals clipped to the visit. Two tools active from seconds 5–15 and 10–20 contribute 15 seconds. The present ACP tool-start timestamp can reflect a pending declaration; capture the transition into execution and its terminal event separately. A tool already running when observation begins gives only a partial interval. Mark live intervals as ongoing and uncertain gaps as unclassified.

**Model time** requires an explicit, scoped model execution measurement. Whole-prompt latency includes scheduling, transport and tools. Subtracting tool and wait time cannot recover model execution. With only tool and wait evidence, a 3m 12s visit can show 1m 04s tools active, 40s waiting and 1m 28s unclassified, with model time not reported. Where different activities overlap, partition wall time at their boundaries and label concurrent categories once. A provider duration without interval boundaries may be displayed as a separate reported measure and cannot fill a wall-clock segment.

### Recovery and delivery

Restore accounting before publishing the session’s initial snapshot. Reconcile outstanding attempts only from common replay or receipt mechanisms that supply a matching stable identity. Never rerun inference to reconstruct usage. Without a recoverable report, mark an interrupted attempt unresolved. A late report updates the original visit even after run completion. A display rewind may remove the originating message while its usage remains part of session consumption.

Opening a preview reads the current session or visit from its endpoint, including immediately after reconnection. HostCore publishes the accounting revision when a fact changes. The read returns only the selected breakdown, and the preview discards superseded replies. The account caches its projection until a fact changes. Keep elapsed-time ticks local to visible live rows. Updating a count should neither rebuild the transcript nor move its reader.

## Implementation order

| Step | Repository seams and deliverable |
| --- | --- |
| 1. Core accounting | Extend InferenceUsage in InferenceResult.cs. Add a session-owned operation store and pure projection, reusing the SQLite transaction and source-generated JSON conventions in AcpSessionStore.cs. Test overlap, replacement and recovery before rendering. |
| 2. Common reporting | Update AcpUsage.cs, AcpConversation.PromptDelivery.cs, AcpHeadlessConversation.cs, AcpConsultClient.cs and AcpConnectorTurn.cs. Feed adopted subagents and tasks through their background owner. Update existing connector and inference consumers to preserve absent fields and share total calculation. |
| 3. Workflow and tool boundaries | Thread captured ownership through workflow submissions, MCP grants, helper calls and the decision request/receipt. Record visit transitions in WorkflowTransitions.Visits.cs and tool execution in AcpConversation.Tools.cs. Keep aggregate policy in Core. |
| 4. Host and web | Publish typed accounting projections on the session bus. Extend AgentStatusLine.tsx and AgentUsageIndicator.tsx for session usage. AgentRailEntry.tsx binds the same preview to inline and pinned headers. Reuse the existing design-system roles and disclosure behavior. |
| 5. Verification | Exercise the existing rail and FakeAcp harness with controlled receipts. Compare projections to scoped source records before enabling a complete total for that scope. |

## Verification matrix

| Requirement | Acceptance test |
| --- | --- |
| R1, R4 | Two visits report 600 and 400, a side turn reports 250. Session 1,250, workflow 1,000, outside 250. Repeat with concurrent sibling forks, a reused conversation, a late cross-provider consult and a routing decision. Changing the focused session cannot reroute a receipt. |
| R2 | Hover the duration in each review pass and its sticky header. Hovering the disclosure leaves the preview closed. Verify the correct figures, keyboard focus, Escape, touch access and narrow bounds. Live updates preserve scroll and fold choices. Expanding shows only the transcript. Inspect a session with recorded usage and no context-window reading. |
| R3 | Test inclusive and disjoint input, cache write, reasoning subsets, absent components and true zero. Test missing request counts, unpriced work, mixed units, inclusive parent costs and cumulative resets. Verify the exact lower bound and its asterisk, estimate label and unavailable states. |
| R4, R5 | Inject duplicate and out-of-order reports, interim 400 then final 600, an unknown overlap and a genuinely repeated request. Kill the host after fake provider execution but before receipt commit. Test both recoverable and unrecoverable responses and replay twice. Verify journal cuts preserve usage and session deletion removes it. |
| R2 timing | Drive overlapping tools, permission waits, measured model work, an agent without model timing, and an outage gap using a controlled clock. Assert elapsed wall time, category unions, and model time omitted when not reported. |
