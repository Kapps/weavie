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
  Defaults["Provider defaults<br/>Model setup or linked role<br/>and separate permissions"] -- "seeds once, at the first open" --> Own["Session's controls<br/>Role · Stock · Values"]
  Pick["A pick, or the agent's own mode switch"] --> Own
  Role["Apply preset · Reset · Save as role"] --> Own
  Own -- "restored at every open" --> Conv[Primary conversation]
  Own -. "Make default · Set default permissions" .-> Defaults
  Defaults --> Headless["Consultations and cross-provider stages"]
```

- **Seeding.** A session with no record takes its provider's saved values and permission defaults, then its
  independent model setup or linked role. An explicit `model` or `role` takes precedence over that selection.
  A role that cannot run on the provider refuses the start before a worktree exists. A fork takes its source's values and role.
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
| Apply a role | `weavie.agent.selectRole` | Applies the model and options to this session. Other model options return to the provider default. Access settings stay as they are. |
| Reset | `weavie.agent.resetToRole` | Restores the model and options from `Stock` and preserves current access settings. |
| Save as role… | `weavie.agent.saveRole` | Saves the confirmed model and options as a named preset and selects it. Replacing a role requires confirmation and affects workflows and any default linked to that name. |
| Make default | `weavie.agent.makeDefault` | Saves an independent model and options for new sessions with this provider. Leaves the session, its reset point and existing roles intact. |
| Make *role* the default | `weavie.agent.makeDefault` | Follows a named role when the session is unedited, its values match the latest definition and linking preserves access. |
| Apply default | `weavie.agent.applyDefault` | Selects the independent model setup in this session. |
| Set default permissions… | `weavie.agent.setDefaultPermissions` | Reviews permission, approval, sandbox and unclassified provider settings before saving them. Plan mode is never saved. |

The actions ship unbound and run in the web through the session's `agent` feature. A failed apply returns the
session to its prior values. The menu shows the host's reason beside the failed action. The prompt stays open
during a save and keeps any typed name on failure.

`WorkflowRoleStore` commits each provider's role assignments, default selection and permission overrides in one
document. On first open, the host moves existing provider defaults into this store. It removes the source only
after the write succeeds. A repeated import keeps newer saved values.

Roles and workflows can set the model, reasoning effort, speed and provider-declared model options. Access
controls and unclassified options require separate review. Collaboration mode stays local to the session.
Before saving, the host waits for pending control picks
and checks the requested values, role link and provider revision. The store checks the revision again under its
write lock. A concurrent role replacement requires a fresh review.

While a workflow stage holds the conversation, the role shown is the stage's, edits are measured against the
stage's agent, and role and default actions are locked with the reason.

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

Opening the segment lists the saved presets and roles, the controls with their values, then the actions.
The star marks the provider default and the check marks the session's selection. A control row opens that control's own picker, and a
two-option control flips in place. Each row's tooltip carries its command's shortcut.

The model has ACP category `model`, effort has `thought_level` and fast mode has `speed` or a known fast switch id.
The plan control is the mode-like control with a `plan` option. A switch offers the agent's own off and on.

## The new-session composer

The Model field lists the provider's independent default when present, named roles, then bare models
(`sessionCreation` / `roles`). The starred default shows the saved setup's summary or the linked role.
Leaving the field untouched or choosing the independent default sends neither `role` nor `model`.
Picking a role or a bare model sends only that selection.

## Code map

- Core: `Agents/AgentControlRules.cs`, `Agents/AgentControlDefaults.cs`, `Agents/AgentRoleCatalog.cs`, `Agents/AgentSeed.cs`,
  `Agents/IAgentSessionControls.cs`, `Sessions/SessionAgentControls.cs`.
- ACP: `AcpConversation.Controls.cs`, `AcpConversationPort.cs` (`PrimaryPort`).
- Host: `HostSession.AgentRoles.cs`, `Agents/AgentControlsProtocol.cs`, `HostCore.WorkflowStart.cs`.
- Web: `agent/agent-roles.ts`, `agent/AgentRoleMenu.tsx`, `agent/AgentRolePrompt.tsx`, `agent/AgentStatusLine.tsx`, `chrome/ChangeMark.tsx`,
  `mobile/NewSessionModelField.tsx`, `mobile/new-session-start.ts`, `mobile/NewSessionRolesCard.tsx`.
