import { CircleArrowUp } from "lucide-solid";
import { createEffect, createSignal, type JSX, Match, onCleanup, Show, Switch } from "solid-js";
import { Portal } from "solid-js/web";
import { homeFeature } from "../bridge";
import { liveKeyHint, liveKeyLabel } from "../commands/keys-live";
import { runCommandWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { notify } from "../notify/notify";
import {
  buildName,
  type DesktopUpdate,
  desktopUpdate,
  desktopUpdateAttention,
  desktopUpdateOpen,
  desktopUpdateTitle,
  desktopUpdateWaitsFor,
  setDesktopUpdateOpen,
} from "./desktop-update-store";
import { registerFloatingPanel } from "./floating-panels";
import { PromptButton } from "./ModalShell";
import { dismissOnOutsideInteraction } from "./popover-dismiss";

/** This device's own update as one title bar icon, beside the window buttons; opens the card that acts on it. */
export function DesktopUpdateControl(): JSX.Element {
  let button!: HTMLButtonElement;
  const [anchor, setAnchor] = createSignal({ right: 0, top: 0 });
  createEffect(() => {
    if (!desktopUpdateOpen()) return;
    const rect = button.getBoundingClientRect();
    // A narrow window hides the title bar, and the card opened by command takes its corner.
    const right = rect.width === 0 ? 0 : window.innerWidth - rect.right;
    setAnchor({ right: Math.max(8, right), top: rect.bottom + 6 });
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
      {(state) => {
        const label = () =>
          `Weavie ${buildName(state().installed)}: ${desktopUpdateTitle(state())}`;
        return (
          <>
            <button
              ref={button}
              type="button"
              class="tb-ctl desktop-update"
              data-attention={desktopUpdateAttention(state())}
              title={label()}
              aria-label={label()}
              aria-expanded={desktopUpdateOpen()}
              onClick={() => setDesktopUpdateOpen((shown) => !shown)}
            >
              <span class="ui-icon">
                <Show
                  when={state().work === "preparing"}
                  fallback={<CircleArrowUp aria-hidden="true" />}
                >
                  <span class="ui-spinner" aria-hidden="true" />
                </Show>
              </span>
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
        );
      }}
    </Show>
  );
}

function UpdateCard(props: { state: DesktopUpdate }): JSX.Element {
  const state = () => props.state;
  const target = () => state().ready ?? state().available ?? state().held;
  const waitsFor = () => desktopUpdateWaitsFor(state()).join(" or ");
  const failed = () => state().failure !== null;
  const command = (id: string, label: string, primary: boolean, args?: unknown): JSX.Element => (
    <PromptButton
      label={label}
      shortcut={liveKeyLabel(id)}
      title={label}
      primary={primary}
      disabled={state().work === "checking" && state().ready === null}
      onClick={() => void runCommandWithFeedback(id, args)}
    />
  );
  const mustDownload = () => state().available !== null && state().blocked !== null;
  const downloadPage = (primary: boolean): JSX.Element =>
    command(CommandIds.openDesktopReleasePage, "Download Page", primary);
  const installOnQuit = (label: string, on: boolean): JSX.Element =>
    command(CommandIds.installDesktopUpdateOnQuit, label, false, { on });
  return (
    <>
      <h2 id="desktop-update-title" class="ui-section-label ui-card-tag">
        {desktopUpdateTitle(state())}
      </h2>
      <div class="desktop-update-builds">
        <output>
          <Show when={target()} fallback={`Weavie ${buildName(state().installed)}`}>
            {(build) => (
              <>
                <span class="desktop-update-from">{buildName(state().installed)} →</span>{" "}
                {buildName(build())}
              </>
            )}
          </Show>
        </output>
        {/* Download Page opens the same page. */}
        <Show when={state().ready !== null || !(failed() || mustDownload())}>
          <button
            type="button"
            class="ui-link-button"
            title={`See what’s new${liveKeyHint(CommandIds.openDesktopReleasePage)}`}
            onClick={() => void runCommandWithFeedback(CommandIds.openDesktopReleasePage)}
          >
            See what’s new
          </button>
        </Show>
      </div>
      <Show when={waitsFor()}>
        <div>{waitsFor()} has to update first</div>
      </Show>
      <Show when={state().failure ?? state().blocked}>
        {(reason) => (
          <div class="desktop-update-problem" classList={{ failed: failed() }}>
            {reason()}
          </div>
        )}
      </Show>
      <Show
        when={
          state().work !== "preparing" && (state().ready !== null || state().work !== "downloading")
        }
      >
        <Show when={state().ready !== null && state().mode !== "off"}>
          <label class="confirm-check">
            <span class="ui-icon">
              <input
                type="checkbox"
                checked={state().mode === "always"}
                onChange={(event) =>
                  void homeFeature("settings")
                    .request("set", {
                      key: "updates.mode",
                      value: event.currentTarget.checked ? "always" : "ask",
                    })
                    .catch((error: unknown) => notify("error", String(error)))
                }
              />
            </span>
            Always update when you restart Weavie
          </label>
        </Show>
        <footer class="confirm-actions">
          <Switch fallback={command(CommandIds.checkDesktopUpdate, "Check for Updates", false)}>
            <Match when={state().ready !== null}>
              <Switch>
                <Match when={state().onQuit}>{installOnQuit("Cancel Install", false)}</Match>
                <Match when={state().mode !== "always"}>
                  {installOnQuit("Install on Next Restart", true)}
                </Match>
              </Switch>
              {command(CommandIds.restartDesktopUpdate, "Restart to Update", true)}
            </Match>
            <Match when={mustDownload()}>{downloadPage(true)}</Match>
            <Match when={failed()}>
              {downloadPage(false)}
              {command(
                state().available === null
                  ? CommandIds.checkDesktopUpdate
                  : CommandIds.downloadDesktopUpdate,
                "Try Again",
                true,
              )}
            </Match>
            <Match when={state().available !== null}>
              {command(CommandIds.downloadDesktopUpdate, "Download", true)}
            </Match>
          </Switch>
        </footer>
      </Show>
    </>
  );
}
