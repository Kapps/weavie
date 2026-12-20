import type { AgentStart, SessionRoles } from "../bridge";
import type { ControlMenuOption } from "../chrome/ControlMenu";

const ROLE = "role:";
const MODEL = "model:";
const SETUP = "setup";

// What a start runs: the one picked, else the default role, else the model a fresh conversation opens on.
const effective = (listed: SessionRoles, picked: AgentStart): AgentStart =>
  picked ??
  (listed.default !== null
    ? { role: listed.default }
    : listed.opening !== null
      ? { model: listed.opening }
      : null);

/** How a start reads, as the session's status line will: a role's model and name, or a model alone. */
export function sessionStartLabel(listed: SessionRoles, picked: AgentStart): string {
  if (picked === null && listed.setup !== null) return listed.setup;
  const start = effective(listed, picked);
  if (start === null) return "Agent's default";
  if ("model" in start) {
    return listed.models.find((model) => model.id === start.model)?.label ?? start.model;
  }
  const role = listed.roles.find((candidate) => candidate.name === start.role);
  return role === undefined ? start.role : `${role.model} (${role.name})`;
}

/** The provider's roles, the default starred and one that can't be taken greyed with its reason, then its models. */
export const sessionStartOptions = (listed: SessionRoles): ControlMenuOption[] => [
  ...(listed.setup === null
    ? []
    : [
        {
          id: SETUP,
          label: "Default",
          detail: listed.setup,
          starred: true,
          group: null,
          description: null,
        },
      ]),
  ...listed.roles.map((role) => ({
    id: ROLE + role.name,
    label: role.name,
    description: role.unavailable,
    group: "Roles",
    detail: role.summary,
    starred: role.name === listed.default,
    unavailable: role.unavailable !== null,
  })),
  ...listed.models.map((model) => ({
    id: MODEL + model.id,
    label: model.label,
    description: model.description,
    group: "Models",
  })),
];

/** The start a menu row picks. */
export const sessionStartOf = (id: string): AgentStart =>
  id === SETUP
    ? null
    : id.startsWith(MODEL)
      ? { model: id.slice(MODEL.length) }
      : { role: id.slice(ROLE.length) };

/** The menu row of what a start runs; none when the agent never said. */
export function sessionStartId(listed: SessionRoles, picked: AgentStart): string {
  if (picked === null && listed.setup !== null) return SETUP;
  const start = effective(listed, picked);
  return start === null ? "" : "model" in start ? MODEL + start.model : ROLE + start.role;
}
