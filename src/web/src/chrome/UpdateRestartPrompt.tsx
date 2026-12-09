import { createEffect, For, type JSX, Show } from "solid-js";
import { ModalShell, modalSubmitKeys, PromptButton } from "./ModalShell";
import { holdText } from "./UpdateIndicator";
import { updateRestartRequest } from "./update-store";

/** Confirms a Restart Now that would end running work, listing it live; Enter and Esc keep it running. */
export function UpdateRestartPrompt(): JSX.Element {
  return (
    <Show when={updateRestartRequest()} keyed>
      {(request) => {
        const keep = () => request.settle(false);
        // Work that ended while the question was open leaves nothing to ask.
        createEffect(() => {
          if (request.ending().length === 0) request.settle(true);
        });
        return (
          <ModalShell
            title="Restart and end this work?"
            onDismiss={keep}
            onKeyDown={modalSubmitKeys(keep, keep)}
            actions={
              <>
                <PromptButton
                  label="Restart Now"
                  shortcut=""
                  title="Restart Now"
                  onClick={() => request.settle(true)}
                />
                <PromptButton
                  label="Keep running"
                  shortcut="Enter"
                  title="Keep running (Enter)"
                  onClick={keep}
                  primary
                  class="confirm-btn-primary"
                  ref={(element) => queueMicrotask(() => element.focus())}
                />
              </>
            }
          >
            <div class="confirm-body">
              <div>
                Restarting ends running turns, scheduled wake-ups and shell jobs. They won't resume.
              </div>
              <ul class="confirm-file-list">
                <For each={request.ending()}>{(hold) => <li>{holdText(hold)}</li>}</For>
              </ul>
            </div>
          </ModalShell>
        );
      }}
    </Show>
  );
}
