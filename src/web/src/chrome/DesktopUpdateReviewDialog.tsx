import { createSignal, type JSX } from "solid-js";
import {
  confirmDesktopUpdate,
  type DesktopUpdateReview,
  desktopUpdateStatus,
} from "./desktop-update-store";
import { ModalShell, PromptButton } from "./ModalShell";

const NEXT_QUIT = "Install on Next Quit";
const ALWAYS = "Always install on quit";

export function DesktopUpdateReviewDialog(props: {
  review: DesktopUpdateReview;
  onClose: () => void;
}): JSX.Element {
  const [busy, setBusy] = createSignal(false);
  const [error, setError] = createSignal("");
  let cancelButton!: HTMLButtonElement;
  let confirmButton!: HTMLButtonElement;
  const isRestart = props.review.action === "restart";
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
  const dismiss = (): void => {
    if (!busy()) props.onClose();
  };
  const confirm = async (): Promise<void> => {
    if (stale() || busy()) return;
    setBusy(true);
    setError("");
    try {
      await confirmDesktopUpdate(props.review);
      props.onClose();
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : String(failure));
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
          const target =
            document.activeElement === cancelButton && !confirmButton.disabled
              ? confirmButton
              : cancelButton;
          target.focus();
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
            onClick={dismiss}
          />
          <PromptButton
            ref={(button) => {
              confirmButton = button;
            }}
            label={label()}
            shortcut=""
            title={label()}
            primary
            disabled={busy() || stale()}
            onClick={() => void confirm()}
          />
        </>
      }
    />
  );
}
