# Session and workflow usage in the agent panel

This feature adds usage to the session status line and the workflow rows already in the agent panel. The panel’s existing transcript, visit order, nesting, and fold controls provide the navigation. A separate insights view, graph, workflow-file viewer, or run picker is outside scope.

## R1. See what a session spent

As a session owner, I want to inspect usage in the agent panel so I can tell how much work came from workflows and how much came from ordinary conversation.

1. WHEN I inspect the session status line’s usage indicator by mouse or keyboard, Weavie SHALL show recorded session usage, including in sessions with no workflow or no context-window reading. It SHALL label session consumption separately from context-window occupancy and account limits.
2. WHEN I inspect the session breakdown, Weavie SHALL identify its largest known contributors, including workflow runs and work outside workflows. WHERE usage is known to belong to this session but its owner is unresolved, Weavie SHALL identify that portion separately.
3. WHEN two review visits consume 600 and 400 tokens and independent conversation consumes 250, the session SHALL show 1,250 tokens, of which 1,000 belong to the workflow and 250 to work outside workflows.
4. WHEN new reports arrive or I reopen the session, the panel SHALL display usage from the session’s recorded evidence without requiring a refresh, a model call, or an active workflow.

## R2. Understand an expensive or slow stage in place

As someone following a workflow, I want usage beside the stage I am reading so I can tell whether the expense came from one large turn, repeated visits, or delegated work.

1. WHEN I hover or keyboard-focus the duration in an existing stage header, Weavie SHALL preview that visit’s usage estimate, including elapsed time, token coverage and estimated API cost when available. A verified subtotal with incomplete coverage SHALL read “At least X”. IF no lower bound can be verified, the total SHALL be unavailable.
2. WHEN I inspect the preview, Weavie SHALL identify known contributing turns, actual models and providers where reported, and delegated work. Opening or closing the stage SHALL continue to disclose its transcript. Usage inspection and live updates SHALL preserve scroll position, focus and fold choices.
3. WHEN a stage repeats, Weavie SHALL distinguish the visits in their existing order and expose the visit count, recorded reason for re-entry, and usage for each pass. Four turns within one review visit SHALL count as one visit. A group or task rollup SHALL count each descendant’s usage once.
4. WHERE recorded states distinguish working from waiting, the stage preview SHALL show those durations and the recorded blocker or decision. WHERE timing evidence exists, the preview SHALL identify observed tool activity and directly reported model time. Intervals with unknown state SHALL be identified as unclassified. Elapsed time SHALL measure wall-clock time even when children run concurrently.

## R3. Read the token breakdown and optional cost

As someone comparing two turns or stages, I want to know which tokens and costs were reported so I can interpret the difference.

1. WHEN common ACP reports or existing Weavie operation receipts provide usage, Weavie SHALL apply the same accounting rules for every provider. The feature SHALL work with the current ACP client without provider-specific transcript readers, model-name rules, local price tables, or an ACP v2 upgrade.
2. WHEN I inspect usage detail, Weavie SHALL show input and output, with fresh input, cache reads, cache writes, and reasoning output where reported or exactly derivable. For 800 input including 300 cached, plus 200 output including 50 reasoning, the total SHALL be 1,000. Unknown components SHALL remain distinguishable from reported zeros: a component with no report SHALL be omitted and named in one “Not reported” line, a component only some reports give SHALL read “At least X”, and a reported zero SHALL be shown.
3. WHERE common reports identify distinct model requests or give an explicit request count, Weavie SHALL show the request count for the covered scope. Agent turns and tool calls SHALL retain their own labels. If only those counts exist, model request count SHALL be omitted and named as not reported.
4. WHEN a monetary estimate is attributable to a call, visit, or session, Weavie SHALL label it “Estimated API cost” and preserve its currency. A cumulative USD reading advancing from 0.12 to 0.17 SHALL yield 0.05 USD for a visit only if the baseline, scope, currency and ownership support that difference. Credits SHALL keep their reported unit.
5. IF currencies differ or amounts may overlap, the combined cost SHALL be unavailable. IF only some contributions are priced, Weavie SHALL show their sum as a lower bound, “At least X”, and name the unpriced work. Individually supported estimates SHALL remain visible in detail. An API estimate SHALL be distinguished from a billed charge or subscription allowance used.

## R4. Charge work to the visit that started it

As a workflow author, I want each visit to keep the work it caused, even when another stage has started by the time a result arrives.

1. WHEN a visit initiates a turn, fork, subagent, model-backed tool, consultation, background task, or workflow decision, its usage SHALL belong to that visit across conversations and providers. A late result SHALL update the originating visit. An independent side conversation SHALL count toward the session outside the visit.
2. WHEN a reviewer uses 1,000 tokens, a child uses 400 and a separate consult uses 250, the visit SHALL show 1,650. IF the parent instead reports 1,400 including the child, the visit SHALL still show 1,650. IF a subsequent turn uses tokens to read the consult’s answer, Weavie SHALL attribute those tokens to that turn’s owner.
3. WHEN a fork or resume carries forward an earlier usage balance, Weavie SHALL count only the new work. Replayed reports SHALL preserve totals. A genuinely repeated request with its own usage SHALL count even if the operation failed.
4. IF reports might overlap, or a subagent’s model work has no verifiable coverage, Weavie SHALL withhold the affected total and identify the gap in detail. A known session total with an unknown visit split SHALL retain its session scope.

## R5. Trust live and saved totals

As someone making spending decisions from these figures, I want to know when a number is complete and whether it survives an interruption.

1. WHILE a report is outstanding, Weavie SHALL mark the affected total pending. IF settled usage is incomplete, it SHALL identify the missing coverage and show verified contributions only as a known subtotal. For two reported visits of 800 and 200 tokens and a third unreported visit, 1,000 SHALL be labeled as a subtotal. Sessions without recorded usage SHALL show usage as unavailable.
2. WHEN an interim count of 400 is followed by a final count of 600 for the same work, Weavie SHALL replace the interim count. IF the operation is cancelled without a final report, it SHALL retain the observed contribution and withhold a complete total.
3. IF Weavie restarts after a request is processed but before usage is saved, it SHALL recover the report when the common interface supplies it, apply it once to the original owner, and otherwise leave coverage unresolved.
4. WHEN a test run repeats a review, forks concurrent work, invokes a cross-provider consult, and overlaps ordinary session work, every complete visit, run and session total SHALL reconcile exactly to non-overlapping reports for that scope, both live and after restart and replay.
