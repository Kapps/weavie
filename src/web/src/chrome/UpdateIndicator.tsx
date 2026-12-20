import { Minus } from "lucide-solid";
import { createEffect, createSignal, For, type JSX, onCleanup, Show } from "solid-js";
import { Portal } from "solid-js/web";
import { backendName, LOCAL_BACKEND_ID } from "../bridge";
import { keyHint } from "../commands/key-hint";
import { runCommandWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { desktopUpdateStatus } from "./desktop-update-store";
import { dismissOnOutsideInteraction } from "./popover-dismiss";
import { type UpdateHold, updateStateOf } from "./update-store";

const holdReasonText: Record<UpdateHold["reason"], string> = {
  working: "Claude is working",
  "needs-input": "Claude awaits input",
  "shell-job": "shell job running",
  "waiting-on-task": "waiting on a scheduled task",
  "recent-input": "recent keyboard input",
};
export const holdText = (hold: UpdateHold): string =>
  `${hold.session}: ${holdReasonText[hold.reason]}`;

/**
 * The pending-update indicator, at home in the status footer beside the branch: a compact
 * "⟳ Update ready" segment that opens a card (a portalled popover anchored above it, so the footer's
 * `overflow: hidden` can't clip it) with current holds and the explicit Restart Now action.
 */
export function UpdateIndicator(props: { backendId: string }): JSX.Element {
  const state = () => updateStateOf(props.backendId);
  const target = () =>
    desktopUpdateStatus() !== null && props.backendId !== LOCAL_BACKEND_ID
      ? backendName(props.backendId)
      : null;
  const label = () => (target() === null ? "Update ready" : `${target()} update ready`);
  const restartLabel = () => (target() === null ? "Restart Now" : `Restart ${target()} Now`);
  const [open, setOpen] = createSignal(false);
  // The chip's bottom-right in viewport coords, captured on open; the card anchors its own bottom-right there.
  const [anchor, setAnchor] = createSignal<{ right: number; bottom: number } | null>(null);
  // Close when the episode genuinely ends (not on a reconnect's transient clear — see `updatePending`).
  createEffect(() => {
    if (!state().pending) {
      setOpen(false);
    }
  });

  const toggle = (event: MouseEvent & { currentTarget: HTMLElement }): void => {
    const rect = event.currentTarget.getBoundingClientRect();
    setAnchor({ right: window.innerWidth - rect.right, bottom: window.innerHeight - rect.top + 6 });
    setOpen((v) => !v);
  };
  // The chip counts as inside: its own onClick toggles the card, so the two don't race.
  dismissOnOutsideInteraction(".update-card, .update-chip", () => setOpen(false));
  createEffect(() => {
    if (open())
      onCleanup(registerFloatingPanel("update-details", () => setOpen(false), "popover").dispose);
  });

  return (
    <Show when={!state().restarting && state().pending}>
      <button
        type="button"
        class="footer-seg update-chip"
        classList={{ "update-chip-open": open() }}
        title={
          state().manual
            ? `${label()} — applies when you restart. Click for details.`
            : `${label()} — applies when your workspace is quiet. Click for details.`
        }
        onClick={toggle}
      >
        <span class="update-chip-glyph" aria-hidden="true">
          ⟳
        </span>
        {label()}
      </button>
      <Show when={open() && anchor()} keyed>
        {(pos) => (
          <Portal>
            <output
              class="update-card"
              ref={(el) => {
                el.style.right = `${pos.right}px`;
                el.style.bottom = `${pos.bottom}px`;
              }}
            >
              <div class="update-card-head">
                <span class="update-card-title">{label()}</span>
                <button
                  type="button"
                  class="update-card-collapse ui-icon-button"
                  title="Collapse"
                  aria-label="Collapse update details"
                  onClick={() => setOpen(false)}
                >
                  <Minus />
                </button>
              </div>
              <span class="update-card-body">
                {state().manual
                  ? "Applies when you restart."
                  : "Applies automatically once the workspace is quiet and you haven't typed for two minutes."}{" "}
                Pending composer text is restored after the reload.
              </span>
              <ul class="update-card-holds">
                <For each={state().holds ?? []}>{(hold) => <li>{holdText(hold)}</li>}</For>
              </ul>
              <button
                type="button"
                class="update-card-restart ui-button"
                title={`Restart now to apply the update${keyHint(CommandIds.restartForUpdate)}`}
                onClick={() => void runCommandWithFeedback(CommandIds.restartForUpdate)}
              >
                {restartLabel()}
                {keyHint(CommandIds.restartForUpdate)}
              </button>
            </output>
          </Portal>
        )}
      </Show>
    </Show>
  );
}

import { registerFloatingPanel } from "./floating-panels";
