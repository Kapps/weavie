# Workflow agent selection

Status: partially built. `agents`, a stage's `agent` or `role`, and `continue`, `fork`, and `fresh` on the session's own
provider run end to end in native ACP sessions, and a `fresh` stage runs on another provider with no card; `check` and
run history are not built.
Extends [workflows.md](workflows.md).

## Purpose

One workflow run uses different models for different stages: a top model writes the spec, a workhorse implements it,
and another vendor's model reviews the result. A stage names what runs it; Weavie applies that and fails loudly when
it can't.

## Naming agents

A workflow defines its agents once, by name, and steps refer to them. Every id is the provider's own, never a label
and never inferred.

```yaml
agents:
  <name>:
    provider: codex-acp            # required: model and option ids mean nothing without their provider
    model: gpt-6.1-sol             # optional; omitted means that provider's model as it stands
    options: { reasoning_effort: high }   # optional; the provider's config option ids and values
```

A stage's `agent` (`check` takes one too once it exists) is one of those names; a step can't define an agent inline. A step with no
`agent` runs on the **session's own model**: the one the session had outside the run. A `continue` or `fork` step's
agent is on the session's provider; only a `fresh` step's may be on another.

```yaml
id: spec-then-build
description: Spec with Fable, build with Opus, review with Codex.
inputs: { feature: text }
agents:
  planner: { provider: claude-acp, model: claude-fable-5-1, options: { effort: xhigh } }
  builder: { provider: claude-acp, model: opus }
  reviewer: { provider: codex-acp, model: gpt-6-astra }
stages:
  - id: spec
    run:
      prompt: Interview me, then write docs/specs/<slug>/design.md for "{{inputs.feature}}".
    agent: planner
    outputs: { dir: text }
    then: { ask: "Approve {{spec.dir}}/design.md?", by: user, choices: { approve: build, revise: spec } }
  - id: build
    run:
      prompt: Implement {{spec.dir}}/design.md.
    agent: builder
  - id: review
    run:
      prompt: Review this branch against {{spec.dir}}/design.md and report findings.
    agent: reviewer
    context: fresh
    outputs: { findings: list }
```

## Roles

A stage can ask for a role instead of an agent: `role: planner` beside its `run`. A role is a name the user owns, with
one agent per session provider, saved user-wide in `~/.weavie/workflow-roles.json`; `planner` can be Fable in Claude
sessions and Astra in Codex sessions. Workflows carry no description of a role and Weavie ships none; `planner`,
`builder`, and `reviewer` are a convention. A step takes `agent` or `role`, not both, so a role never overrides a pinned
agent and an undefined `agent` still fails at load.

- **Filling one.** The agent saves a role with `weavie.workflow.setRole` (role, session provider, and an agent of
  provider, model, and options) and reads them from `listWorkflows`. The new-session composer shows the chosen workflow's roles
  in a Roles card under the session's Model field, collapsed by default: collapsed it shows only a role that needs an
  agent, so a workflow whose roles are all set is one line, and opened it lists each filled one as its saved agent,
  opened to change it. A role that needs an agent has the Agent, Model, Effort, and Fast mode pickers, the model prefilled by the decision provider when it is confident
  (evidence: the role's name and the prompts of the stages that use it; choices: the provider's models). The Agent
  picker puts a role on another provider where its stages can run there, and Start saves what was picked or changed.
- **Resolving.** Preparing a run resolves every role for the session's provider, so a launch never holds an unfilled
  role; the run keeps the resolved agents, and a later change to a role affects the next run. From then on a role's
  stage is a pinned agent's: the same hold, step open, and refusals.
- **Nothing is substituted.** A role with nothing saved, a saved model the provider no longer offers, a provider that
  offers no model choice, and terminal Claude all refuse the start. While the provider's models are still being
  listed, a saved role is trusted until its stage opens.

See [workflow-roles/design.md](workflow-roles/design.md).

## Where a step runs

Each conversation keeps its provider. Main stays usable while a stage runs in its own conversation.

| `context` | Session's provider | Another provider |
| --- | --- | --- |
| `continue` | switches the model on the live conversation | refused |
| `fork` | a conversation forked from the session's, opened on the step's model, in a replyable card | refused: a conversation can't be copied across providers |
| `fresh` | a conversation opened on the step's model, in a replyable card | the same stage with no card: a headless conversation on that provider |

- **`continue`** changes the session's conversation in place with the same call the pane's model picker makes. Stage
  turns are delivered only while the session is idle, so a switch always lands between turns. The turn is sent only
  after the agent confirms every change.
- **`fork` and `fresh`** steps own their conversation, so the session's conversation is untouched. Weavie copies main's
  controls, including permission mode, then applies the step's model and options before prompting. A stage
  naming no agent keeps those captured controls; the workflow cannot change permission mode. A conversation kept
  for later visits takes main's permission mode again at each visit; a `{ reuse: <stage> }` step names no agent and
  runs on that stage's.
- **Another provider** runs a `fresh` step, and the `{ reuse: <stage> }` steps that continue it, as a
  [headless conversation](agent-consultation.md#headless-conversations): the same prompt, stage block, tools and
  `completeStage` as any stage, on a process that lives for one turn. It receives what the workflow owns: its
  rendered prompt and args, the outputs it references, and the files in the shared worktree. There is no generated
  handoff summary.

### A stage on another provider

```mermaid
flowchart LR
  Stage["fresh stage · role: reviewer"] --> Where{its agent's provider}
  Where -- the session's --> Card["conversation card on the session's agent"]
  Where -- another --> Headless["headless conversation<br/>one process per turn, no card"]
  Card --> Out["completeStage: outputs, decisions"]
  Headless --> Out
  Headless -. "its agent's own id, kept with the run" .-> Next["next turn: a new process continues it"]
```

- **Same stage, no card.** `WorkflowConversationOwner` drives it as it drives a card: open or restore, apply the model
  and then the options with the same refusals, send each turn, pause when it ends. Nothing in the workflow file says
  where a role's agent lives, so the built-in workflows are unchanged.
- **The turn is sent as written.** It carries the stage's prompt and stage block and nothing else: Weavie's guidance
  for an agent in a session speaks of the user, the pane and consulting, none of which this agent has, and each tool
  it is listed describes itself.
- **Nobody watches or replies.** The run line names the stage's agent (`review on reviewer (codex-acp gpt-6.2-astra)`)
  and the session shows as working. A turn that ends with the stage still open pauses the run with the agent's last
  message, since no reply could move it on; Resume sends the stage's turn again.
- **The user's settings for that provider apply.** Its conversation opens on the control values the user last chose
  in a session of that provider, the permission mode included; main's mode is never copied across. A saved mode
  that provider no longer offers pauses the run unsent, naming what it offers. A saved option the stage's model
  doesn't offer doesn't apply.
- **Its edits aren't reviewed as the agent's.** Nothing reports its tool calls, so a file it changes in the worktree
  shows as an uncommitted change and not in the agent-edits review.
- **Continuing.** The run's record keeps the agent's own conversation id by opening stage, so a loop back, a
  `{ reuse }` stage, a Resume, or a session reload continues it in a new process. One that can't be continued is
  replaced by a new one with the same transcript line a lost card gets.
- **Ending.** Cancel, Jump to Stage, the run ending, and the session unloading end the process. A process that
  dies, a sign-in the provider demands, or a model it doesn't offer pauses the run with that reason.

Model is applied first and each option after it, validated against what the agent advertises at that moment, because
the available options depend on the model. Every axis the step doesn't set returns to the session's own value where
the agent advertises it, so a step never inherits the previous step's options.

## The session's own model

- A workflow change is never recorded as the session's own value. Only a pick is; see
  [session-agent-controls.md](session-agent-controls.md).
- The run persists one **hold**: the step and the values it holds over the session's own (its agent's model and
  options, plus any picks made during it). The session keeps its own values itself. The hold is recorded before the
  change is applied. Main reopening during `continue` while the run is live (a restart, `/clear`, Rewind, a reload
  after a host restart) opens on the session's values overlaid with the held values, model first.
- When a `continue` step names nothing, the conversation returns to the session's own values before its turn and the
  run stops holding any. When a run ends or is cancelled, it returns once the session is idle; a failed return is
  shown as an error and the hold is dropped. A run that ended without returning, because the host stopped first,
  holds nothing on reload: the reopened conversation is already on the session's own values.
- The picker still works during a run. Used while the open step of a live run holds values, it changes that step
  only; used otherwise, including while the next step is still waiting to open, it changes the session's own value.
  The permission mode and the plan control always change the session's own value.

## Refusals

Nothing is substituted. Each refusal names the step, what it asked for, and what the provider advertises.

| When | Refused |
| --- | --- |
| Load (`validateWorkflow`) | an `agents` entry that isn't `provider`, `model`, `options`, or that omits `provider`; a step `agent` that names no entry |
| Run start | a role with no agent for the session's provider, or saved with a model it no longer offers; any step with an `agent` or `role` on a terminal Claude session (use the Claude ACP agent); a `continue` or `fork` step whose agent's provider differs from the session's; a `fresh` step on a provider that is unknown, unavailable or can't run headless, or asking for a model that provider doesn't list; a `skill` step on another provider; a `fork` of a conversation on another provider; a model the session's provider doesn't advertise; an option in the `mode` category; an unknown option or value on a step whose model is the one in effect |
| Step open | a model, option, or value the conversation doesn't advertise at that moment |

A refusal at run start leaves no run. A step opens all or nothing: when it can't, the conversation returns to the
session's own values for every axis the step changed, with a transcript line (`Workflow: plan didn't open, back on
Opus 5.5`), the run holds nothing, and the run pauses with the refusal as its reason, unsent: `Workflow spec-then-build
paused: Stage "plan" sets option "fast", which the agent doesn't advertise; it advertises effort, ultracode, agent.`
Resume opens the step again. When the return fails too, the reason adds why, and the hold stays for the run's end to
return.

The options an agent advertises depend on its model, so a step that switches the model has its options checked when it
opens, after the switch. A run started by `weavie.session.new` starts before the new session's agent advertises
anything: only a terminal session or a provider mismatch is refused up front, before a worktree exists, and every
other problem pauses the run when its first stage opens.

Options in the `mode` category (permission and sandbox modes) are refused because a repository's workflow file must
not raise what the agent may do without asking.

Another provider's model is checked at run start against `AgentModelCatalog`, when that holds a current list, and
again with its options when its conversation opens, which is the authoritative list.

## Visibility

- The pane's model control shows the running model with no new UI: the switch goes through the same control state.
- Each change on the session's conversation adds one transcript line naming the model and every option the step sets:
  `Workflow: implement runs on Opus 5.5, Effort High`, and at the end `Workflow: spec-then-build ended, back on Fable 5.1`.
- The header's run tooltip adds the current step's agent while that step holds values over the session's own; between
  a step completing and the next opening it names none:
  `spec-then-build · build on builder · working`.
- A stage with its own card shows its model there; a stage on another provider is named on the run line.
- The session list is unchanged.

## Run history

Each step records the provider, model, and options it actually ran with, and tokens per model. Both agents report
tokens per model on every turn (`_meta.quota.model_usage`). Neither reports a price, so history holds tokens, not
currency, and Weavie keeps no price table.

## Architecture

The engine stays provider-free: it reads `agents` as opaque provider ids, persists the hold it is handed, and asks its
port to refuse a definition before a run exists (`IWorkflowRunPort.Refusal`, called outside the runner's lock). Each
`WorkflowKickoff` names the stage it opens (`Opens`, empty for a question or a turn within the stage); the session
looks up that stage's agent with `WorkflowRunner.AgentOf`. `WorkflowAgentControls` in Core is the one place that
checks agents against the advertised axes and words refusals.

`HostSession` opens a stage, returns an ended run, and handles a pick behind one gate, never while holding the
runner's lock. The stage's turn is delivered only while the session is idle; before sending it the session records the
hold and calls `IStructuredAgentControls.ApplyControlsAsync`, an awaited, unremembered batch beside the picker's
`SetControl` on the same ordered queue. It completes once the agent confirms each change, faults with the advertised
values when one isn't offered at that moment, and faults when the conversation is replaced first. A fault returns the
conversation to the session's own values and pauses the run through `WorkflowRunner.RefuseOpen`, which pauses only
while the run still owes that stage's turn; the turn-failure path stays for a turn that couldn't be sent. The conversation reads the held values from `IAgentControlHold` when it
opens, as it reads the stage block from `IAgentTurnContext`.

A stage whose agent is on another provider gets its conversation from `AgentConsultation.OpenHeadlessAsync` and not
from the session's agent: `WorkflowConversationOwner` asks one `IStructuredAgentConversations` or the other and drives
both through `IAgentConversation`. Its registry grant can't consult, main's mode is not applied to it, and
`WorkflowRunner.KeepConversationSession` stores the agent's id in the stage's `WorkflowFrame`.
`WorkflowStageExecution.TurnEnded` pauses a visit whose headless turn ended with its stage open.

```mermaid
flowchart LR
  Stage[Stage opens] --> Where{context}
  Where -- continue --> Live[Record the hold, then set model,<br/>then options on the session's conversation]
  Where -- fork / fresh --> Own[Open the step's own conversation<br/>and set model, then options]
  Live --> Ok{confirmed?}
  Own --> Ok
  Ok -- yes --> Turn[Send the stage's turn]
  Ok -- no --> Back[Return to the session's own values] --> Pause[Pause the run with the reason]
```

## Verified behaviour

Observed on 2026-11-10 by giving a codeword on one model, switching, and reading which model answered from the usage
report.

| Agent | Result |
| --- | --- |
| claude-agent-acp 0.102.0 | Fable 5.1 → Opus 5.5 → Fable 5.1 on one conversation kept the codeword. A fork opened on the default model, took a different one, and left its parent's model alone. |
| codex-acp 2.6.0 | Astra → Sol → Astra kept the codeword. A fork opened on the default model, took a different one, and left its parent's model alone. |
| Terminal Claude 2.1.321 | `--resume <id> --model` keeps context but restarts the process. `/model` in the pane rewrites the user's default model in `~/.claude/settings.json`. |

What a switch costs:

- The first turn on a new model reads the whole conversation uncached: on Claude, 30k of a 41k-token conversation was
  written to the cache again. A long spec conversation is paid for once more when the build stage continues it, so a
  build that needs only the spec file is cheaper as `fresh`.
- The context window changes with the model: Codex reported 258k on Astra and 475k on Sol. A conversation larger
  than the new model's window is the agent's to compact; if it errors instead, the turn fails and the run pauses
  with that error.
- The option set changes with the model: Claude's `fast` is absent on Fable 5.1.

## Deferred

- A card, a live transcript, replies and approvals for a stage on another provider.
- A stage on another provider in a terminal Claude session.
- A `skill` stage on another provider: nothing checks that agent offers the command, so it is refused at run start.
- Per-step models on terminal Claude.
- A model override on a decision.
