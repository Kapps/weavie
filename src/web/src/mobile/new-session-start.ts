import type { AgentStart, SessionRoles } from "../bridge";
import type { ControlMenuOption } from "../chrome/ControlMenu";

const ROLE = "role:";
const MODEL = "model:";

/** How a start reads, as the session's status line will: a role's model and name, or a model alone. */
export function sessionStartLabel(listed: SessionRoles, picked: AgentStart): string {
  if (picked !== null && "model" in picked) {
    return listed.models.find((model) => model.id === picked.model)?.label ?? picked.model;
  }
  const role = listed.roles.find(
    (candidate) => candidate.name === (picked?.role ?? listed.default),
  );
  return role === undefined
    ? (listed.opening ?? "Agent's default")
    : `${role.model} (${role.name})`;
}

/** The provider's roles, the default starred and one that can't be taken greyed with its reason, then its models. */
export const sessionStartOptions = (listed: SessionRoles): ControlMenuOption[] => [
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
  id.startsWith(MODEL) ? { model: id.slice(MODEL.length) } : { role: id.slice(ROLE.length) };

/** The menu row of a start: the picked one, else the default role. */
export const sessionStartId = (start: AgentStart, listed: SessionRoles): string =>
  start === null
    ? listed.default === null
      ? ""
      : ROLE + listed.default
    : "model" in start
      ? MODEL + start.model
      : ROLE + start.role;
