import { type JSX, Show } from "solid-js";
import type { ClientSession } from "../bridge";
import { ControlMenu } from "../chrome/ControlMenu";
import { AgentRoleMenu } from "./AgentRoleMenu";
import { AgentRolePrompt } from "./AgentRolePrompt";
import {
  agentControlState,
  closeControlPicker,
  openControlAxis,
  setAgentControl,
} from "./agent-controls-store";
import { PERMISSIONS, ROLE_MENU, SAVE_ROLE } from "./agent-roles";

// The popover that opens above a status-line segment (or from a `/model`-style command). AgentStatusLine owns the
// `agentControlPickerOpen` gate (whenever any picker is open) so the composer's Enter/Escape commands stand down.
export function AgentControlPicker(props: { session: ClientSession | null }): JSX.Element {
  // Keyed on the axis id alone: a host re-push rebuilds the axes, which must not reset keyboard navigation mid-use.
  const axisId = () => (props.session === null ? null : openControlAxis());
  return (
    <>
      {/* Keyed: each acts on its session after closing itself, when an accessor would read stale. */}
      <Show when={axisId() === SAVE_ROLE || axisId() === PERMISSIONS ? props.session : null} keyed>
        {(session) => <AgentRolePrompt session={session} permissions={axisId() === PERMISSIONS} />}
      </Show>
      <Show when={axisId() === ROLE_MENU ? props.session : null} keyed>
        {(session) => <AgentRoleMenu session={session} />}
      </Show>
      <Show when={axisId()} keyed>
        {(id) => (
          <Show
            when={
              props.session !== null &&
              agentControlState(props.session).axes.find((candidate) => candidate.id === id)
            }
          >
            {(axis) => (
              <ControlMenu
                axis={axis()}
                class="agent-control-picker"
                inside=".agent-control-picker, .agent-status-axis"
                onPick={(optionId) => {
                  if (props.session !== null) setAgentControl(props.session, id, optionId);
                  closeControlPicker();
                }}
                onClose={closeControlPicker}
              />
            )}
          </Show>
        )}
      </Show>
    </>
  );
}
