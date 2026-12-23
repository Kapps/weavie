import { createEffect, For, type JSX, on, Show } from "solid-js";
import { ModalShell, modalSubmitKeys, PromptButton } from "./ModalShell";
import { updateRestartRequest } from "./update-store";

/** Confirms a Restart Now that would end running work, listing it live; Enter and Esc keep it running. */
export function UpdateRestartPrompt(): JSX.Element {
  return (
    <Show when={updateRestartRequest()} keyed>
      {(request) => {
        const keep = () => request.settle(false);
        // Work that ended while the question was open leaves nothing to ask.
        createEffect(
          on(
            request.ending,
            (ending) => {
              if (ending.length === 0) request.settle(true);
            },
            { defer: true },
          ),
        );
        return (
          <ModalShell
            title={request.title}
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
              <Show when={request.ending().length > 0}>
                <div>
                  Restarting ends running turns, scheduled wake-ups and terminals. They won't
                  resume.
                </div>
                <ul class="confirm-file-list">
                  <For each={request.ending()}>{(work) => <li>{work}</li>}</For>
                </ul>
              </Show>
            </div>
          </ModalShell>
        );
      }}
    </Show>
  );
}
