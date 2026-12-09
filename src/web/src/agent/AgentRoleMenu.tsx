import { createSignal, type JSX, onMount, Show } from "solid-js";
import type { ClientSession } from "../bridge";
import { ControlMenu } from "../chrome/ControlMenu";
import { keyHint } from "../commands/key-hint";
import { runCommandWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import {
  agentControlState,
  changeAgentRole,
  closeControlPicker,
  openControlPicker,
  setAgentControl,
} from "./agent-controls-store";
import { roleMenuOptions, roleMenuPick, roleMenuValue } from "./agent-roles";

/** The session asked for a role name, or null; its status line shows the prompt in the menu's place. */
const [naming, setNaming] = createSignal<ClientSession | null>(null);

/** Opens the prompt that names a role for `session` (from Save As in the menu or the Save Role command). */
export const promptForRoleName = (session: ClientSession): void => {
  setNaming(session);
};

/** The session whose role name prompt is open, or null. */
export const roleNamePromptSession = (): ClientSession | null => naming();

/** Closes the role name prompt. */
export const closeRoleNamePrompt = (): void => {
  setNaming(null);
};

/** The role segment's menu: the roles, every control, and the actions over them. */
export function AgentRoleMenu(props: { session: ClientSession }): JSX.Element {
  const state = () => agentControlState(props.session);
  const run = (commandId: string, args: Record<string, unknown>): void =>
    void runCommandWithFeedback(commandId, args);
  const pick = (id: string): void => {
    const picked = roleMenuPick(id);
    closeControlPicker();
    if (picked.kind === "role") {
      run(CommandIds.selectRole, { value: picked.role });
    } else if (picked.kind === "axis") {
      const axis = state().axes.find((candidate) => candidate.id === picked.axis);
      const other = axis?.options.find((option) => option.id !== axis.value);
      // A switch flips in place; anything else opens its own picker.
      if (axis !== undefined && state().roles.switches.includes(axis.id) && other !== undefined) {
        setAgentControl(props.session, axis.id, other.id);
      } else {
        openControlPicker(picked.axis);
      }
    } else if (picked.kind === "reset") {
      run(CommandIds.resetToRole, {});
    } else if (picked.kind === "save") {
      run(CommandIds.saveRole, {});
    } else {
      run(CommandIds.makeDefaultRole, {});
    }
  };
  return (
    <ControlMenu
      axis={{
        label: "Model and role",
        value: roleMenuValue(state().roles),
        options: roleMenuOptions(state(), (commandId) =>
          commandId === null ? "" : keyHint(commandId),
        ),
      }}
      class="agent-control-picker agent-role-menu"
      inside=".agent-control-picker, .agent-status-axis"
      onPick={pick}
      onClose={closeControlPicker}
    />
  );
}

/** Names the role the session's values are saved as; an existing name asks once more before replacing it. */
export function AgentRoleNamePrompt(props: { session: ClientSession }): JSX.Element {
  let input: HTMLInputElement | undefined;
  const [name, setName] = createSignal("");
  const [confirming, setConfirming] = createSignal(false);
  const exists = (): boolean =>
    agentControlState(props.session).roles.available.some((role) => role.name === name().trim());
  const save = (): void => {
    const role = name().trim();
    if (role.length === 0) return;
    if (exists() && !confirming()) {
      setConfirming(true);
      return;
    }
    changeAgentRole(props.session, "saveRole", { role, replace: confirming() });
    closeRoleNamePrompt();
  };
  onMount(() => input?.focus());
  return (
    <form
      class="control-menu agent-control-picker agent-role-name"
      data-agent-keeps-focus
      onSubmit={(event) => {
        event.preventDefault();
        save();
      }}
      onKeyDown={(event) => {
        if (event.key === "Escape") {
          event.stopPropagation();
          closeRoleNamePrompt();
        }
      }}
      onFocusOut={(event) => {
        if (!event.currentTarget.contains(event.relatedTarget as Node | null))
          closeRoleNamePrompt();
      }}
    >
      <label class="ui-draft">
        <input
          ref={input}
          class="ui-field"
          aria-label="Role name"
          placeholder="Role name, e.g. cheap"
          value={name()}
          onInput={(event) => {
            setName(event.currentTarget.value);
            setConfirming(false);
          }}
        />
      </label>
      <Show when={confirming()}>
        <small role="alert">{name().trim()} exists. Press Enter again to replace it.</small>
      </Show>
    </form>
  );
}
