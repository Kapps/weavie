// Per-session composer control state (model / mode / permissions / slash). Every live session receives its
// own controls stream; selection only chooses which owned state the status line renders.

import { createSignal } from "solid-js";
import type { AgentControlState, ClientSession } from "../bridge";
import type { CommandIds } from "../commands/types";
import { createSessionFeatureValue } from "../messaging/session-feature-value";
import { notify } from "../notify/notify";
import { NO_AGENT_ROLES } from "./agent-roles";

const EMPTY: AgentControlState = {
  ready: false,
  rewindable: false,
  axes: [],
  roles: NO_AGENT_ROLES,
  slash: [],
};
const stateFor = createSessionFeatureValue<{ state: AgentControlState }, AgentControlState>(
  "agent",
  "controls",
  ({ state }) => state,
);
// Which axis id's picker is open (null = none); the composer owns the one active picker at a time.
const [openAxis, setOpenAxis] = createSignal<string | null>(null);

/** One exact session's control surface; empty before its host has reported one. */
export function agentControlState(session: ClientSession | null): AgentControlState {
  return stateFor(session) ?? EMPTY;
}

/** Sends a live provider-owned control change for a session to its host. */
export function setAgentControl(session: ClientSession, axis: string, value: string): void {
  if (!session.closed) {
    session.feature("agent").publish("setControl", { axis, value });
  }
}

/** Wait for the provider before dismissing the picker. */
export async function changeAgentRole(
  session: ClientSession,
  ...args: ["applyRole", { role: string }] | ["resetRole" | "applySetup"]
): Promise<void> {
  await session.feature("agent").request(args[0], args[1] ?? {});
}

/** Commit the choices visible at the time of the action, subject to host confirmation. */
export async function saveAgentSettings(
  session: ClientSession,
  ...args:
    | ["saveRole", { role: string; replace: boolean }]
    | ["makeDefault" | "setDefaultPermissions"]
): Promise<void> {
  const [action, preset] = args;
  const { axes, roles } = agentControlState(session);
  if (roles.locked !== null) throw new Error(roles.locked);
  if (roles.defaults === null) throw new Error("The session is still opening.");
  const { revision, link } = roles.defaults;
  const review = {
    revision,
    link,
    values: Object.fromEntries(axes.map((axis) => [axis.id, axis.value])),
  };
  const message = await session
    .feature("agent")
    .request<string, Record<string, unknown>>(
      action,
      preset === undefined ? review : { ...preset, review },
    );
  notify("info", message);
}

/** The axis whose picker is currently open, or null. */
export function openControlAxis(): string | null {
  return openAxis();
}

/** Opens the picker for an axis (from a `/model`-style command). */
export function openControlPicker(axis: string): void {
  setOpenAxis(axis);
}

/** Toggles an axis's picker: a status-line segment closes the picker it opened, and switches axes otherwise. */
export function toggleControlPicker(axis: string): void {
  setOpenAxis((current) => (current === axis ? null : axis));
}

/** Closes any open control picker. */
export function closeControlPicker(): void {
  setOpenAxis(null);
}

/** Why the session cannot take this kind of side question. */
export const asideRefusal = (
  session: ClientSession | null,
  command: typeof CommandIds.askAgentAside | typeof CommandIds.askAgentFreshAside,
): string | null =>
  agentControlState(session).slash.some((entry) => entry.commandId === command)
    ? null
    : "This agent can't answer side questions";
