# Workflow run rail: tasks

Each task is testable on its own. Host and wire tasks come before the client tasks that read them.

## Engine (`src/Weavie.Workflows`, tests in `tests/Weavie.Workflows.Tests`)

- [x] 1. Add the visit record, the run's visit list and the environment clock; open and complete a visit for a plain
  stage. Test: `WorkflowVisitTests` start and complete, with times from the fixed clock. (R1.1 to R1.3)
- [x] 2. Visits for `if` skip, groups, `foreach` lists and tasks, and a `then` loop's second pass. Test:
  `WorkflowVisitTests`. (R1.4)
- [x] 3. Visits across pause, resume, revise, jump, cancel and a rejected completion. Test: `WorkflowVisitTests`.
  (R1.4)
- [x] 4. Progress items per work stage with task sub-items. Test: `WorkflowProgressTests` on both built-in workflows.
  (R1.5)
- [x] 5. `summary` in the schema, reader and semantics, including the reference check. Test: `WorkflowReaderTests`,
  schema tests, `BuiltInWorkflowTests` unchanged. (R7.1, R7.2, R7.7)
- [x] 6. Kickoffs carry visit and purpose; the summary turn on reaching done; none on cancel or pause. Test:
  `WorkflowTransitionsTests`, `WorkflowNestedTransitionsTests`. (R7.3 to R7.5)

## Host and wire (`src/Weavie.Core`, `src/Weavie.Hosting`)

- [x] 7. `AgentTurnOrigin.Workflow`, set on kickoff submissions; preferences still sent; no terminal prefix. Test:
  `WorkflowAdapterTests`, `AcpWorkflowTests`. (R2)
- [x] 8. Blocks on the session's run wire, kept for a finished run; TypeScript types. Test: `HostCoreWorkflowTests`,
  `session-store.test.ts`. (R6.1, R6.5)
- [x] 9. Run and visit pane rows, the rail publisher, and reconcile on load. Test: `HostCoreWorkflowTests` for order
  and for no rows after reload. (R3.1 to R3.4, R3.6)
- [x] 10. Mark a stage's own conversation as a workflow conversation. Test: `HostCoreWorkflowConversationTests`.
  (R3.5)
- [x] 11. Setting `agent.foldWorkflowStages` through the display payload and the e2e harness. Test: settings test.
  (R8)
- [x] 12. Establish what Rewind and `/clear` do to a live run today, with a Hosting test that pins it, and state the
  rail's behavior there in `requirements.md`. (design risk: Rewind)

## Client (`src/web/src/agent`)

- [x] 13. Projection: run and stage entries, extents, hidden workflow prompts, `from you` and findings counts. Test:
  `AgentPaneMessages.test.ts`. (R4)
- [x] 14. `composeRail`: folding, nesting depth, splicing an opened or current own-conversation stage, recomputed
  indexes. Test: `AgentWorkflowRail.test.ts`. (R5.6, R5.8, R5.10, R5.15, R5.18)
- [x] 15. Wire the composed transcript into the pane model; stop drawing workflow conversations as cards; point the
  working line at the stage row. Test: model tests. (R5.16, R5.17, R9)
- [x] 16. Title row and stage row components with the rail line, marks, skipped and reason states. Test: first cases
  of `e2e/functional/workflow-run-rail.spec.ts`. (R5.1 to R5.9)
- [x] 17. Open and close a finished stage in its frame, one at a time, keeping the clicked row in place, and hold its head at the
  pane's top while it is read. Test: e2e. (R5.12 to R5.14)
- [x] 18. Apply folds only while following the bottom. Test: e2e with a scrolled-up reader; `corepack pnpm run
  e2e:perf`. (R5.10, R5.11)
- [x] 19. Header bar with states, tooltips and compact layout; remove the old header text and styles. Test: rewrite
  `workflow-status-line.spec.ts`. (R6.1 to R6.3, R6.5, R6.7)
- [x] 20. The reveal command and click-to-jump. Test: e2e. (R6.4)
- [x] 21. The bar in the terminal Claude pane header. Test: `workflow-large-inference.spec.ts`. (R6.6)

## Finish

- [x] 22. Rewrite the remaining workflow e2e specs that assert the old header text or stage cards:
  `new-session-workflow`, `workflow-agent`, `workflow-shared-documents`, `workflow-step-context`,
  `workflow-nested-stages`. (R9)
- [x] 23. Closing summary end to end in the rail spec, and replay time measured on a fifty-task run. (R7.6, design
  risk: long loops)
- [x] 24. Delete the mockup code and files. Test: `corepack pnpm run verify`. (R9)
- [x] 25. Update the documents in R10.
