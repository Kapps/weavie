// What the status line and the role menu show for a session's role: the model and role, then only what differs.

import type { AgentControlAxis, AgentControlState } from "../bridge";
import type { ControlMenuOption } from "../chrome/ControlMenu";
import { CommandIds } from "../commands/types";
import { agentControlCommand } from "./agent-control-commands";

type Roles = AgentControlState["roles"];

/** No role, nothing changed: a session before its host reported any. */
export const NO_AGENT_ROLES: Roles = {
  role: null,
  defaultRole: null,
  edited: false,
  changed: [],
  plan: null,
  fast: null,
  approval: null,
  sandbox: null,
  switches: [],
  on: [],
  available: [],
  locked: null,
  defaults: null,
};

/** The menu the role segment opens; not an axis id, so it never collides with a provider's. */
export const ROLE_MENU = "weavie:role";
export const SAVE_ROLE = "weavie:saveRole";
export const PERMISSIONS = "weavie:permissions";

export const modelAxis = (axes: readonly AgentControlAxis[]): AgentControlAxis | undefined =>
  axes.find((axis) => axis.category === "model");

/** How a changed control reads beside the model: an icon for fast mode and for plan mode, its value otherwise. */
export function changedGlyph(axis: AgentControlAxis, roles: Roles): "fast" | "plan" | null {
  if (axis.id === roles.fast) return "fast";
  return axis.id === roles.plan && axis.value === "plan" ? "plan" : null;
}

/**
 * The controls shown beside the model: those that differ from the role and that the protocol gives a kind of their
 * own (effort, fast mode) or that are the permission and plan controls. Any other change shows as the mark alone.
 */
export function changedAxes(state: Pick<AgentControlState, "axes" | "roles">): AgentControlAxis[] {
  const { roles } = state;
  return state.axes.filter(
    (axis) =>
      roles.changed.includes(axis.id) &&
      (axis.category === "thought_level" ||
        axis.category === "mode" ||
        axis.id === roles.fast ||
        axis.id === roles.plan),
  );
}

/** Every control with its value, for the role segment's tooltip. */
export const controlSummary = (axes: readonly AgentControlAxis[]): string =>
  axes.map((axis) => `${axis.label} ${axis.valueLabel}`).join(" · ");

export type RoleMenuPick =
  | { kind: "role"; role: string }
  | { kind: "axis"; axis: string }
  | { kind: "reset" | "save" | "default" | "setup" | "permissions" };

const ROLE = "role:";
const AXIS = "axis:";

/** A row's id back as what it stands for. */
export function roleMenuPick(id: string): RoleMenuPick {
  if (id.startsWith(ROLE)) return { kind: "role", role: id.slice(ROLE.length) };
  if (id.startsWith(AXIS)) return { kind: "axis", axis: id.slice(AXIS.length) };
  return { kind: id as "reset" | "save" | "default" | "setup" | "permissions" };
}

/** The selected row: the session's role. */
export const roleMenuValue = (roles: Roles): string =>
  roles.role === null && roles.defaults?.onSetup ? "setup" : `${ROLE}${roles.role ?? ""}`;

/**
 * The roles, then every control, then the actions; a rule starts each part after the first. `hint` gives the
 * shortcut text of the command a row runs, so each row advertises its keyboard path.
 */
export function roleMenuOptions(
  state: Pick<AgentControlState, "axes" | "roles">,
  hint: (commandId: string | null) => string,
): ControlMenuOption[] {
  const { axes, roles } = state;
  const rows: ControlMenuOption[] = roles.available.map((role) => ({
    id: `${ROLE}${role.name}`,
    label: role.name,
    description: role.unavailable,
    group: null,
    detail: role.summary,
    starred: role.name === roles.defaultRole,
    unavailable: role.unavailable !== null || roles.locked !== null,
    ...(roles.locked === null ? {} : { title: roles.locked }),
  }));
  const defaults = roles.defaults;
  if (defaults?.setup != null) {
    rows.unshift({
      id: "setup",
      label: "Default",
      description: null,
      group: null,
      detail: defaults.setup,
      starred: true,
      unavailable: roles.locked !== null,
      title: roles.locked ?? `Apply default${hint(CommandIds.applyDefault)}`,
    });
  }
  const part = (options: ControlMenuOption[]): void => {
    if (rows.length > 0 && options[0] !== undefined) options[0].rule = true;
    rows.push(...options);
  };
  part(
    axes.map((axis) => ({
      id: `${AXIS}${axis.id}`,
      label: axis.label,
      description: null,
      group: null,
      detail: axis.valueLabel,
      marked: roles.changed.includes(axis.id),
      title: `${axis.label}${hint(agentControlCommand(axis, roles))}`,
    })),
  );
  const action = (id: string, label: string, commandId: string): ControlMenuOption => ({
    id,
    label,
    description: null,
    group: null,
    unavailable: roles.locked !== null,
    title: roles.locked ?? `${label}${hint(commandId)}`,
  });
  const isDefault = defaults?.link
    ? defaults.link === roles.defaultRole
    : defaults?.onSetup === true;
  const label = isDefault
    ? `Default for ${defaults?.provider}`
    : defaults?.link
      ? `Make ${defaults.link} the default`
      : "Make default";
  part([
    ...(roles.edited
      ? [
          action(
            "reset",
            roles.role === null ? "Reset" : `Reset to ${roles.role}`,
            CommandIds.resetToRole,
          ),
        ]
      : []),
    action("save", "Save as role…", CommandIds.saveRole),
    {
      ...action("default", label, CommandIds.makeDefaultRole),
      unavailable: roles.locked !== null || isDefault || defaults?.summary == null,
      ...(defaults?.summary == null ? {} : { detail: defaults.summary }),
    },
    action("permissions", "Set default permissions…", CommandIds.setDefaultPermissions),
  ]);
  return rows;
}
