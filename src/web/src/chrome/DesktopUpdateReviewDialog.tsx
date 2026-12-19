import { createSignal, For, type JSX, onCleanup, onMount, Show } from "solid-js";
import { nextIndex } from "../list-navigation";
import {
  confirmDesktopRestart,
  confirmDesktopUpdateConsent,
  type DesktopRestartReview,
  type DesktopUpdateReview,
  desktopUpdateStatus,
  reviewDesktopRestart,
} from "./desktop-update-store";
import { ModalShell, PromptButton } from "./ModalShell";

const NEXT_QUIT = "Install on Next Quit";
const ALWAYS = "Always install on quit";

export function DesktopUpdateReviewDialog(props: {
  review: DesktopUpdateReview;
  onClose: () => void;
}): JSX.Element {
  const isRestart = props.review.action === "restart";
  const [busy, setBusy] = createSignal(false);
  const [error, setError] = createSignal("");
  const [loading, setLoading] = createSignal(isRestart);
  const [restart, setRestart] = createSignal<DesktopRestartReview | null>(null);
  const [changed, setChanged] = createSignal(false);
  let pendingReview: AbortController | undefined;
  let riskList: HTMLUListElement | undefined;
  let cancelButton!: HTMLButtonElement;
  let confirmButton!: HTMLButtonElement;
  const label = () =>
    isRestart
      ? desktopUpdateStatus()?.mode === "Off"
        ? "Install and Restart"
        : "Restart to Update"
      : props.review.action === "nextQuit"
        ? NEXT_QUIT
        : ALWAYS;
  const description = isRestart
    ? "Restarting closes all Weavie windows."
    : props.review.action === "nextQuit"
      ? "The newest eligible ready build installs the next time you quit."
      : "Ready desktop updates will install each time you quit.";
  const stale = () =>
    desktopUpdateStatus()?.readyToInstall?.id !== props.review.offer.id ||
    (!isRestart && desktopUpdateStatus()?.mode !== "Ask");
  const actionLabel = () =>
    isRestart && !loading() && restart() === null ? "Retry Review" : label();
  const showError = (failure: unknown): void => {
    setError(failure instanceof Error ? failure.message : String(failure));
  };
  const collect = async (): Promise<void> => {
    const pending = new AbortController();
    pendingReview = pending;
    setLoading(true);
    setError("");
    setChanged(false);
    try {
      setRestart(await reviewDesktopRestart(props.review.offer, pending.signal));
    } catch (failure) {
      if (!pending.signal.aborted) showError(failure);
    } finally {
      if (!pending.signal.aborted) setLoading(false);
    }
  };
  onMount(() => {
    if (isRestart) void collect();
  });
  onCleanup(() => pendingReview?.abort());
  const dismiss = (): void => {
    if (!busy()) props.onClose();
  };
  const confirm = async (): Promise<void> => {
    if (stale() || busy() || loading()) return;
    const preview = restart();
    const { action, offer } = props.review;
    if (action === "restart" && preview === null) {
      await collect();
      return;
    }
    setBusy(true);
    setError("");
    try {
      if (preview !== null) {
        const updated = await confirmDesktopRestart(preview.id);
        if (updated !== null) {
          setRestart(updated);
          setChanged(true);
          queueMicrotask(() => cancelButton.focus());
          return;
        }
      } else if (action !== "restart") {
        await confirmDesktopUpdateConsent(action, offer.channel);
      }
      props.onClose();
    } catch (failure) {
      if (isRestart) {
        setRestart(null);
        setChanged(false);
      }
      showError(failure);
    } finally {
      setBusy(false);
    }
  };

  return (
    <ModalShell
      class="desktop-update-review"
      title={label()}
      description={
        <>
          <p>
            Desktop build {props.review.offer.build} · {props.review.offer.channel}
          </p>
          <p>{description}</p>
          <Show when={isRestart}>
            <p>
              Unsaved edits and pending input, including drafts for remote sessions, may be lost.
              Only the last workspace may reopen.
            </p>
            <p>Remote agents and terminals keep running.</p>
            <Show when={loading() || busy()}>
              <p role="status">Checking work in every Weavie window…</p>
            </Show>
            <Show when={changed()}>
              <p role="status">Work changed. Review the list before restarting.</p>
            </Show>
            <Show when={restart()}>
              {(result) => (
                <Show
                  when={result().risks.length > 0}
                  fallback={<p>No local work was reported.</p>}
                >
                  <ul
                    ref={riskList}
                    class="desktop-restart-risks"
                    aria-label="Local work affected by restart"
                    tabIndex={-1}
                  >
                    <For each={result().risks}>
                      {(risk) => (
                        <li class="ui-row ui-row-stack">
                          <span class="ui-row-text">
                            <span class="ui-row-name">
                              {risk.workspace} · {risk.session}
                            </span>
                            <span class="ui-row-note">{risk.reason}</span>
                          </span>
                        </li>
                      )}
                    </For>
                  </ul>
                </Show>
              )}
            </Show>
          </Show>
          <p role="status" class="desktop-update-error">
            {stale()
              ? "The ready update changed. Close this dialog and review the current offer."
              : error()}
          </p>
        </>
      }
      onDismiss={dismiss}
      onKeyDown={(event) => {
        if (event.key === "Escape") {
          event.preventDefault();
          event.stopImmediatePropagation();
          dismiss();
        }
        if (event.key === "Tab") {
          event.preventDefault();
          const controls: HTMLElement[] = [];
          if (riskList?.isConnected) controls.push(riskList);
          if (!cancelButton.disabled) controls.push(cancelButton);
          if (!confirmButton.disabled) controls.push(confirmButton);
          const active = document.activeElement;
          const index = active instanceof HTMLElement ? controls.indexOf(active) : -1;
          controls[nextIndex(index, event.shiftKey ? -1 : 1, controls.length, "wrap")]?.focus();
        }
      }}
      actions={
        <>
          <PromptButton
            ref={(button) => {
              cancelButton = button;
              queueMicrotask(() => cancelButton.focus());
            }}
            label="Cancel"
            shortcut="Esc"
            title="Cancel (Esc)"
            disabled={busy()}
            onClick={dismiss}
          />
          <PromptButton
            ref={(button) => {
              confirmButton = button;
            }}
            label={actionLabel()}
            shortcut=""
            title={actionLabel()}
            primary
            disabled={busy() || loading() || stale()}
            onClick={() => void confirm()}
          />
        </>
      }
    />
  );
}
