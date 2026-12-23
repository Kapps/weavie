import { createSignal, type JSX, onCleanup, Show } from "solid-js";
import { dispatchCommand, registerCommand } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { ModalShell, modalSubmitKeys, PromptButton } from "./ModalShell";
import { commandTarget, type RailSession } from "./session-store";

/** Asks for a session's display name; the branch stays as it is, and an emptied field goes back to its name. */
export function RenameSessionPrompt(): JSX.Element {
  const [target, setTarget] = createSignal<RailSession | null>(null);
  onCleanup(
    registerCommand(CommandIds.renameSessionPrompt, (args, context) => {
      const session = commandTarget(args, context);
      if (session === undefined) return false;
      setTarget(session);
    }),
  );
  return (
    <Show when={target()} keyed>
      {(session) => <RenameSessionDialog session={session} onClose={() => setTarget(null)} />}
    </Show>
  );
}

function RenameSessionDialog(props: { session: RailSession; onClose: () => void }): JSX.Element {
  let input!: HTMLInputElement;
  const [error, setError] = createSignal("");
  const submit = async (): Promise<void> => {
    const result = await dispatchCommand(CommandIds.renameSession, {
      id: props.session.id,
      backendId: props.session.backendId,
      name: input.value,
    });
    if (result.ok) props.onClose();
    else setError(result.error ?? "Couldn't rename the session.");
  };
  return (
    <ModalShell
      title="Rename session"
      class="session-prompt"
      onDismiss={props.onClose}
      onKeyDown={modalSubmitKeys(() => void submit(), props.onClose)}
      actions={
        <>
          <PromptButton
            label="Cancel"
            shortcut="Esc"
            title="Cancel (Esc)"
            onClick={props.onClose}
          />
          <PromptButton
            label="Rename"
            shortcut="Enter"
            title="Rename (Enter)"
            onClick={() => void submit()}
            primary
          />
        </>
      }
    >
      <input
        class="session-prompt-input ui-field"
        type="text"
        aria-label="Name"
        spellcheck={false}
        autocomplete="off"
        placeholder={props.session.branchTitle}
        value={props.session.title}
        ref={(element) => {
          input = element;
          queueMicrotask(() => {
            element.focus();
            element.select();
          });
        }}
      />
      <div class="session-prompt-hint">Branch: {props.session.branch}</div>
      <Show when={error() !== ""}>
        <div class="session-prompt-error" role="alert">
          {error()}
        </div>
      </Show>
    </ModalShell>
  );
}
