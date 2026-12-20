import { RefreshCw, X } from "lucide-solid";
import {
  createEffect,
  createSignal,
  createUniqueId,
  type JSX,
  on,
  onCleanup,
  onMount,
  Show,
} from "solid-js";
import { Portal } from "solid-js/web";
import { liveKeyHint } from "../commands/keys-live";
import { runCommandWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { DesktopUpdatePanel } from "./DesktopUpdatePanel";
import { DesktopUpdateReviewDialog } from "./DesktopUpdateReviewDialog";
import {
  type DesktopUpdateStatus,
  desktopUpdateRecoveryRequest,
  desktopUpdateReview,
  desktopUpdateStatus,
  setDesktopUpdateReview,
} from "./desktop-update-store";
import { registerFloatingPanel } from "./floating-panels";
import { dismissOnOutsideInteraction } from "./popover-dismiss";
import "./desktop-update-control.css";

export function DesktopUpdateControl(props: { showBuild?: boolean }): JSX.Element {
  return (
    <Show when={desktopUpdateStatus()}>
      {(status) => <DesktopUpdateButton status={status} showBuild={props.showBuild === true} />}
    </Show>
  );
}

function DesktopUpdateButton(props: {
  status: () => DesktopUpdateStatus;
  showBuild: boolean;
}): JSX.Element {
  const id = createUniqueId();
  const [open, setOpen] = createSignal(false);
  let trigger!: HTMLButtonElement;
  const ready = () => props.status().readyToInstall !== null;
  const name = () => (ready() ? "Desktop update ready" : "Desktop updates");
  const label = () => {
    const status = props.status();
    if (ready()) return "Desktop update";
    return props.showBuild ? `${status.installedVersion}.${status.installedBuild}` : name();
  };
  const close = (restoreFocus: boolean): void => {
    setOpen(false);
    if (restoreFocus) trigger.focus();
  };

  createEffect(() => {
    if (desktopUpdateReview() !== null) close(false);
  });
  createEffect(
    on(
      desktopUpdateRecoveryRequest,
      () => {
        setDesktopUpdateReview(null);
        setOpen(true);
      },
      { defer: true },
    ),
  );

  return (
    <>
      <button
        ref={trigger}
        type="button"
        class="desktop-update-trigger ui-button"
        classList={{ "desktop-update-trigger-ready": ready() }}
        aria-label={name()}
        aria-haspopup="dialog"
        aria-expanded={open()}
        aria-controls={open() ? id : undefined}
        title={name()}
        onClick={() => (open() ? close(true) : setOpen(true))}
      >
        <span class="ui-icon" aria-hidden="true">
          <RefreshCw />
        </span>
        <span class="desktop-update-trigger-label">{label()}</span>
      </button>
      <Show when={open()}>
        <DesktopUpdatePopover id={id} trigger={trigger} status={props.status} close={close} />
      </Show>
      <Show when={desktopUpdateReview()} keyed>
        {(review) => (
          <DesktopUpdateReviewDialog
            review={review}
            onClose={() => {
              setDesktopUpdateReview(null);
              if (!open()) trigger.focus();
            }}
          />
        )}
      </Show>
    </>
  );
}

function DesktopUpdatePopover(props: {
  id: string;
  trigger: HTMLButtonElement;
  status: () => DesktopUpdateStatus;
  close: (restoreFocus: boolean) => void;
}): JSX.Element {
  let panel!: HTMLElement;
  const heading = `${props.id}-heading`;
  onMount(() => {
    const place = (): void => {
      const anchor = props.trigger.getBoundingClientRect();
      const top = anchor.bottom + 16;
      const left = Math.max(12, Math.min(anchor.right, window.innerWidth - 12) - panel.offsetWidth);
      panel.style.top = `${top}px`;
      panel.style.left = `${left}px`;
    };
    const observer = new ResizeObserver(place);
    observer.observe(props.trigger);
    observer.observe(panel);
    window.addEventListener("resize", place);
    onCleanup(() => {
      observer.disconnect();
      window.removeEventListener("resize", place);
    });
    place();
    const primary = panel.querySelector<HTMLButtonElement>("[data-update-primary]");
    (primary ?? panel).focus();
    dismissOnOutsideInteraction(`#${CSS.escape(props.id)}, .desktop-update-trigger`, () =>
      props.close(false),
    );
    onCleanup(registerFloatingPanel(props.id, () => props.close(true), "popover").dispose);
  });

  return (
    <Portal>
      <section
        ref={panel}
        id={props.id}
        class="desktop-update-card ui-card"
        role="dialog"
        tabIndex={-1}
        aria-labelledby={heading}
        onKeyDown={(event) => {
          if (event.key !== "Escape") return;
          event.preventDefault();
          event.stopPropagation();
          props.close(true);
        }}
      >
        <h2 class="ui-section-label ui-card-tag" id={heading}>
          Desktop updates
        </h2>
        <button
          type="button"
          class="desktop-update-close ui-icon-button"
          aria-label="Close desktop updates"
          title={`Close desktop updates${liveKeyHint(CommandIds.closeFloatingPanel)}`}
          onClick={() => props.close(true)}
        >
          <X />
        </button>
        <DesktopUpdatePanel status={props.status} run={(id) => void runCommandWithFeedback(id)} />
      </section>
    </Portal>
  );
}
