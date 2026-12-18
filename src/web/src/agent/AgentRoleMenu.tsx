import { createSignal, type JSX, onCleanup } from "solid-js";
import type { ClientSession } from "../bridge";
import { ControlMenu } from "../chrome/ControlMenu";
import { keyHint } from "../commands/key-hint";
import { dispatchCommandInSession } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { notify } from "../notify/notify";
import {
  agentControlState,
  closeControlPicker,
  openControlPicker,
  setAgentControl,
} from "./agent-controls-store";
import { roleMenuOptions, roleMenuPick, roleMenuValue } from "./agent-roles";

const actions = {
  reset: CommandIds.resetToRole,
  save: CommandIds.saveRole,
  permissions: CommandIds.setDefaultPermissions,
  setup: CommandIds.applyDefault,
  default: CommandIds.makeDefaultRole,
};

/** The session's roles, controls and default actions. */
export function AgentRoleMenu(props: { session: ClientSession }): JSX.Element {
  const state = () => agentControlState(props.session);
  const [pending, setPending] = createSignal<string>();
  const [error, setError] = createSignal<{ id: string; message: string }>();
  let closed = false;
  onCleanup(() => {
    closed = true;
  });
  const pick = async (id: string): Promise<void> => {
    if (pending()) return;
    const picked = roleMenuPick(id);
    if (picked.kind === "axis") {
      const axis = state().axes.find((candidate) => candidate.id === picked.axis);
      const other = axis?.options.find((option) => option.id !== axis.value);
      if (axis !== undefined && state().roles.switches.includes(axis.id) && other !== undefined) {
        setAgentControl(props.session, axis.id, other.id);
        closeControlPicker();
      } else {
        openControlPicker(picked.axis);
      }
      return;
    }
    setPending(id);
    setError(undefined);
    const result =
      picked.kind === "role"
        ? await dispatchCommandInSession(props.session, CommandIds.selectRole, {
            value: picked.role,
          })
        : await dispatchCommandInSession(props.session, actions[picked.kind], {});
    setPending(undefined);
    if (result.ok) {
      if (!closed) closeControlPicker();
    } else if (result.error) {
      if (closed || !options().some((row) => row.id === id)) notify("warn", result.error);
      else setError({ id, message: result.error });
    }
  };
  const options = () => {
    const rows = roleMenuOptions(state(), (commandId) =>
      commandId === null ? "" : keyHint(commandId),
    );
    const saving = rows.find(({ id }) => id === pending());
    if (saving?.id === "default") saving.label = "Saving…";
    const failure = error();
    const row = rows.find(({ id }) => id === failure?.id);
    if (row && failure) row.description = failure.message;
    return rows;
  };
  return (
    <ControlMenu
      axis={{
        label: "Model and role",
        value: roleMenuValue(state().roles),
        options: options(),
      }}
      class="agent-control-picker agent-role-menu"
      inside=".agent-control-picker, .agent-status-axis"
      onPick={(id) => void pick(id)}
      onClose={closeControlPicker}
    />
  );
}
