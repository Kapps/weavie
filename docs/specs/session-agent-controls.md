# Session agent controls and roles

**Status:** implemented

A session owns its agent controls. A pick of model, effort, fast mode or permission mode changes that session and
nothing else. A **role** is a saved model with options; a session sits on one, and the status line shows the model, the
role, and only what differs from it.

Extends [native-acp-composer-controls.md](native-acp-composer-controls.md) and
[workflow-roles/design.md](workflow-roles/design.md).

## What a session owns

`SessionAgentControls` lives on the session's slot, outlives its conversations and backends, and is saved with the
session in `sessions.json`:

| Part | Meaning |
| --- | --- |
| `Role` | The role the session is on, or none. |
| `Opened` | Every control as the agent opened on it before anything was restored: the provider's own default. |
| `Stock` | Every control as it stood when the role was applied or the session first opened. An edit is measured against it. |
| `Values` | What the session's conversation restores at every open: new, load, resume, `/clear`, Rewind. |

The ACP conversation reaches it through `AgentSessionContext.Controls` (`IAgentSessionControls`). Only the primary
conversation reads and writes it; a side question opens on the primary's live values, and a stage card on what its
owner captured.

```mermaid
flowchart LR
  Defaults["Provider defaults<br/>acp-controls.json + default role per provider"] -- "seeds once, at the first open" --> Own["Session's controls<br/>Role · Stock · Values"]
  Pick["A pick, or the agent's own mode switch"] --> Own
  Role["Apply a role · Reset · Save as"] --> Own
  Own -- "restored at every open" --> Conv[Primary conversation]
  Own -. "Make default" .-> Defaults
  Defaults --> Headless["Consultations and cross-provider stages"]
```

- **Seeding.** A session with no record starts on `AgentControlDefaults`: the provider's saved values with its default
  role's model and options over them. `weavie.session.new` takes `role` to start on another one; a role that doesn't
  run on the provider refuses the start before a worktree exists. A fork starts on its source's values and role.
- **A pick** is recorded once the agent confirms it. A pick can move other controls (a model with different efforts),
  so every value the session owns is read again from the agent's answer.
- **A value the agent stops offering** is dropped from that session, with an error line.
- **A provider change** forgets the record, since another provider's axis ids mean nothing, and seeds again on the
  role the session was on.

## Roles

Roles are the entries of `WorkflowRoleStore`, per provider. A workflow stage's `role: planner` and a session's role
are the same thing.

| Action | Command | Effect |
| --- | --- | --- |
| Apply a role | `weavie.agent.selectRole` | Its model, then its options; every other control a role sets returns to the provider default: the saved one, else what the agent opened on. This session only. |
| Reset | `weavie.agent.resetToRole` | Every control a role sets returns to `Stock`. |
| Save as | `weavie.agent.saveRole` | Saves the session's model and role-settable controls as a role of its provider and puts the session on it. An existing name is replaced only on request. |
| Make default | `weavie.agent.makeDefault` | Moves the star: the session's role becomes its provider's default role (kept per provider in `workflow-roles.json`), and its permission mode becomes the provider's (never plan mode). A session on no role, or edited from its role, is refused with the reason: save it as a role first. |

All four ship unbound and run in the web, which asks the host over the session's `agent` feature. A failed apply
returns the session to the values it had.

A role sets every control except the permission mode and the control that enters plan mode
(`AgentControlRules.RoleSettable`); workflows follow the same rule.

While a workflow stage holds a role on the session's own conversation, the role shown is the stage's, edits are
measured against the stage's agent, and the four actions refuse with the reason.

## The status line

One segment names the model and the role: `Opus 5.5 (builder)`. Beside it, only controls that differ:

| Differs | Shown as |
| --- | --- |
| Effort | its value |
| Fast mode | a bolt, filled when on and outlined when off |
| Plan mode | a filled map |
| Permission mode | its value |
| Any other control a role sets | the change mark on the role alone |

A change to a control a role sets adds the mark: `Opus 5.5 (builder*)`. The permission and plan controls are not a
role's, so they are measured against what the session started on and add no mark.

Opening the segment lists the roles (the default starred, the session's ticked), then every control with its value
(a changed one marked), then Reset, Save as and Make default. A control row opens that control's own picker, and a
two-option control flips in place. Each row's tooltip carries its command's shortcut.

Nothing here names an agent or a control id. The model is the control of ACP category `model`; effort is
`thought_level`; fast mode is `speed`; the plan control is the mode-like control with a `plan` option; a switch is a
control whose two options are the agent's own off and on.

## The new-session composer

The "Model" field picks what the session starts on and reads as the status line will. It lists the provider's roles
as presets, then its models (`sessionCreation` / `roles`). A model starts the session on it with no role, over the
saved defaults; untouched, the session starts on the default role, or with none on the model a fresh conversation
opens on, which the field names. A start sends `role` or `model`, never both.

## Code map

- Core: `Agents/AgentControlRules.cs`, `Agents/AgentControlDefaults.cs`, `Agents/AgentRoleCatalog.cs`, `Agents/AgentSeed.cs`,
  `Agents/IAgentSessionControls.cs`, `Sessions/SessionAgentControls.cs`.
- ACP: `AcpConversation.Controls.cs`, `AcpConversationPort.cs` (`PrimaryPort`).
- Host: `HostSession.AgentRoles.cs`, `Agents/AgentControlsProtocol.cs`, `HostCore.WorkflowStart.cs`.
- Web: `agent/agent-roles.ts`, `agent/AgentRoleMenu.tsx`, `agent/AgentStatusLine.tsx`, `chrome/ChangeMark.tsx`,
  `mobile/NewSessionModelField.tsx`, `mobile/new-session-start.ts`, `mobile/NewSessionRolesCard.tsx`.
