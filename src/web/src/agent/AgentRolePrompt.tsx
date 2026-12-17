import { createSignal, For, type JSX, onCleanup, onMount, Show } from "solid-js";
import type { ClientSession } from "../bridge";
import { dismissOnOutsideInteraction } from "../chrome/popover-dismiss";
import { notify } from "../notify/notify";
import { agentControlState, closeControlPicker, saveAgentSettings } from "./agent-controls-store";

/** Review an access change or name a preset, keeping the form open until the host commits it. */
export function AgentRolePrompt(props: {
  session: ClientSession;
  permissions: boolean;
}): JSX.Element {
  const roles = () => agentControlState(props.session).roles;
  const defaults = () => roles().defaults;
  const changes = () => defaults()?.permissions ?? [];
  const [name, setName] = createSignal("");
  const [confirmRevision, setConfirmRevision] = createSignal<number>();
  const [error, setError] = createSignal("");
  const [pending, setPending] = createSignal(false);
  const role = () => name().trim();
  const replacing = () =>
    confirmRevision() !== undefined && confirmRevision() === defaults()?.revision;
  const disabled = () =>
    pending() || roles().locked !== null || (props.permissions ? changes().length === 0 : !role());
  let input: HTMLInputElement | undefined;
  let cancel: HTMLButtonElement | undefined;
  let closed = false;
  onCleanup(() => {
    closed = true;
  });
  onMount(() => (input ?? cancel)?.focus());
  const dismiss = () => {
    if (!pending()) closeControlPicker();
  };
  dismissOnOutsideInteraction(".agent-role-name", dismiss);

  const save = async (): Promise<void> => {
    if (disabled()) return;
    setError("");
    if (
      !props.permissions &&
      !replacing() &&
      roles().available.some((item) => item.name === role())
    ) {
      setConfirmRevision(defaults()?.revision);
      return;
    }
    setPending(true);
    try {
      if (props.permissions) await saveAgentSettings(props.session, "setDefaultPermissions");
      else
        await saveAgentSettings(props.session, "saveRole", { role: role(), replace: replacing() });
      if (!closed) closeControlPicker();
    } catch (cause) {
      const reason = cause instanceof Error ? cause.message : String(cause);
      if (closed) {
        notify("warn", reason);
        return;
      }
      setError(reason);
      setPending(false);
      input?.focus();
    }
  };
  return (
    <form
      class="control-menu agent-control-picker agent-role-name"
      data-agent-keeps-focus
      onSubmit={(event) => {
        event.preventDefault();
        void save();
      }}
      onKeyDown={(event) => {
        if (event.key === "Escape") {
          event.stopPropagation();
          dismiss();
        }
      }}
    >
      <Show
        when={props.permissions}
        fallback={
          <>
            <div class="ui-section-label">Save as role</div>
            <label class="ui-draft">
              <input
                ref={input}
                class="ui-field"
                aria-label="Role name"
                placeholder="Role name, e.g. quick-test"
                value={name()}
                readOnly={pending()}
                onInput={(event) => {
                  setName(event.currentTarget.value);
                  setConfirmRevision(undefined);
                  setError("");
                }}
              />
            </label>
            <Show when={replacing()}>
              <div role="alert">
                Replace {role()}? This changes workflows that use it
                {roles().defaultRole === role() ? " and the default for new sessions" : ""}.
              </div>
            </Show>
          </>
        }
      >
        <div class="ui-section-label">Permissions for new {defaults()?.provider} sessions</div>
        <For each={changes()} fallback={<span>No permission changes to save.</span>}>
          {(change) => (
            <div>
              <strong>{change.label}</strong> {change.from} → {change.to}
            </div>
          )}
        </For>
        <span>Plan mode is never saved.</span>
      </Show>
      <Show when={roles().locked ?? error()}>
        {(message) => <div role="alert">{message()}</div>}
      </Show>
      <div class="ui-button-group">
        <button type="submit" class="ui-button ui-button-primary" disabled={disabled()}>
          {pending()
            ? "Saving…"
            : props.permissions
              ? "Set permissions"
              : replacing()
                ? "Replace"
                : "Save"}
        </button>
        <button ref={cancel} type="button" class="ui-button" onClick={dismiss} disabled={pending()}>
          Cancel
        </button>
      </div>
    </form>
  );
}
