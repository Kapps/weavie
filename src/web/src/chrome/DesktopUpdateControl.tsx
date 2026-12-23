import { CircleArrowUp } from "lucide-solid";
import { createEffect, createSignal, type JSX, onCleanup, Show } from "solid-js";
import { Portal } from "solid-js/web";
import { homeFeature } from "../bridge";
import { liveKeyHint } from "../commands/keys-live";
import { runCommandWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { notify } from "../notify/notify";
import {
  buildName,
  type DesktopUpdate,
  desktopUpdate,
  desktopUpdateOpen,
  desktopUpdateStatus,
  setDesktopUpdateOpen,
} from "./desktop-update-store";
import { registerFloatingPanel } from "./floating-panels";
import { dismissOnOutsideInteraction } from "./popover-dismiss";

/** This device's app version, with its update when there is one; opens the card that acts on it. */
export function DesktopUpdateControl(): JSX.Element {
  let button!: HTMLButtonElement;
  const [anchor, setAnchor] = createSignal({ right: 0, top: 0 });
  const status = () => desktopUpdateStatus(desktopUpdate()!);
  createEffect(() => {
    if (!desktopUpdateOpen()) return;
    const rect = button.getBoundingClientRect();
    setAnchor({ right: Math.max(8, window.innerWidth - rect.right), top: rect.bottom + 6 });
    const opener = document.activeElement;
    onCleanup(registerFloatingPanel("desktop-update", close, "popover").dispose);
    dismissOnOutsideInteraction(".desktop-update-card, .desktop-update", close);
    onCleanup(() => {
      if (opener instanceof HTMLElement) opener.focus();
    });
  });
  const close = (): void => void setDesktopUpdateOpen(false);

  return (
    <Show when={desktopUpdate()}>
      {(state) => (
        <>
          <button
            ref={button}
            type="button"
            class="desktop-update ui-button"
            classList={{ "desktop-update-quiet": status() === null }}
            title={`Weavie desktop ${buildName(state().installed)}`}
            aria-label={`Weavie desktop: ${status() ?? buildName(state().installed)}`}
            aria-expanded={desktopUpdateOpen()}
            onClick={() => setDesktopUpdateOpen((shown) => !shown)}
          >
            <span class="ui-icon" aria-hidden="true">
              <CircleArrowUp />
            </span>
            <span class="desktop-update-text">{status() ?? buildName(state().installed)}</span>
          </button>
          <Show when={desktopUpdateOpen()}>
            <Portal>
              <section
                class="desktop-update-card ui-card"
                role="dialog"
                aria-labelledby="desktop-update-title"
                tabindex="-1"
                style={{ right: `${anchor().right}px`, top: `${anchor().top}px` }}
                ref={(element) => queueMicrotask(() => element.focus())}
                onKeyDown={(event) => {
                  if (event.key !== "Escape") return;
                  event.stopPropagation();
                  close();
                }}
              >
                <UpdateCard state={state()} />
              </section>
            </Portal>
          </Show>
        </>
      )}
    </Show>
  );
}

function UpdateCard(props: { state: DesktopUpdate }): JSX.Element {
  const state = () => props.state;
  const progress = (): string => {
    const { work, ready, available } = state();
    if (work === "checking") return "Checking…";
    if (work === "downloading") return `Downloading ${buildName(available!)}…`;
    if (work === "preparing") return `Unpacking ${buildName(ready!)}…`;
    if (ready !== null) return `${buildName(ready)} is ready`;
    if (available !== null) return `${buildName(available)} is available`;
    return state().checked && state().held === null && state().failure === null ? "Up to date" : "";
  };
  const action = (command: string, label: string, args?: unknown): JSX.Element => (
    <button
      type="button"
      class="ui-button"
      classList={{ "ui-button-primary": command === CommandIds.restartDesktopUpdate }}
      title={`${label}${liveKeyHint(command)}`}
      disabled={
        state().work === "preparing" ||
        (state().work !== "idle" && command !== CommandIds.restartDesktopUpdate)
      }
      onClick={() => void runCommandWithFeedback(command, args)}
    >
      {label}
      {liveKeyHint(command)}
    </button>
  );
  return (
    <>
      <h2 id="desktop-update-title" class="ui-section-label ui-card-tag">
        Weavie desktop {buildName(state().installed)}
      </h2>
      <Show when={progress()}>
        <output>{progress()}</output>
      </Show>
      <Show when={state().ready !== null && (state().onQuit || state().mode === "always")}>
        <span class="desktop-update-note">Installs when you quit</span>
      </Show>
      <Show when={state().mode === "off"}>
        <span class="desktop-update-note">Automatic updates are off</span>
      </Show>
      <Show when={state().held}>
        {(held) => (
          <span class="desktop-update-note">
            {buildName(held())} waits for your servers to update
          </span>
        )}
      </Show>
      <Show when={state().failure ?? state().blocked}>
        {(reason) => <span class="desktop-update-problem">{reason()}</span>}
      </Show>
      <div class="desktop-update-actions">
        <Show
          when={state().ready !== null}
          fallback={
            <Show
              when={state().available !== null && state().blocked === null}
              fallback={action(CommandIds.checkDesktopUpdate, "Check for Updates")}
            >
              {action(CommandIds.downloadDesktopUpdate, "Download")}
            </Show>
          }
        >
          {action(CommandIds.restartDesktopUpdate, "Restart to Update")}
          <Show when={state().mode !== "always"}>
            {action(
              CommandIds.installDesktopUpdateOnQuit,
              state().onQuit ? "Don't Install on Quit" : "Install on Next Quit",
              { on: !state().onQuit },
            )}
            <button
              type="button"
              class="ui-button"
              disabled={state().work === "preparing"}
              onClick={() =>
                void homeFeature("settings")
                  .request("set", { key: "updates.mode", value: "always" })
                  .catch((error: unknown) => notify("error", String(error)))
              }
            >
              Always Install on Quit
            </button>
          </Show>
        </Show>
        <Show when={state().failure !== null || state().blocked !== null}>
          <button
            type="button"
            class="ui-button"
            onClick={() => homeFeature("desktopUpdate").publish("releasePage", {})}
          >
            Open Download Page
          </button>
        </Show>
      </div>
    </>
  );
}
