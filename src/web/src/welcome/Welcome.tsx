import { ArrowRight, Cloud, FolderClosed, FolderOpen, Sparkles } from "lucide-solid";
import { createSignal, For, type JSX, Show } from "solid-js";
import { homeFeature, LOCAL_BACKEND_ID } from "../bridge";
import { openRemoteFolder, pickFolderHere } from "../chrome/machine-dialogs";
import { WeavieIcon } from "../chrome/WeavieIcon";
import { GettingStarted } from "../getting-started/GettingStarted";

// The empty-state screen: app mark + wordmark, Getting Started until setup is done, then the actions that open a folder
// and the recent-workspaces list. Config arrives as window.__WEAVIE_WELCOME__; a desktop host's own actions go to it as
// `window.menu` events.
export function Welcome(): JSX.Element {
  const config = window.__WEAVIE_WELCOME__;
  const recents = config?.recents ?? [];
  const listsFolders = config?.listsFolders === true;
  const [settingUp, setSettingUp] = createSignal(config?.setupCompleted === false);
  const menuAction = (payload: { action: string; key?: string }): void =>
    homeFeature("window").publish("menu", payload);

  return (
    <div class="welcome">
      <main class="welcome-inner">
        <header class="welcome-head">
          <span class="welcome-mark" aria-hidden="true">
            <WeavieIcon />
          </span>
          <div class="welcome-titles">
            <h1 class="welcome-wordmark">weavie</h1>
            <p class="welcome-tagline">
              {settingUp() ? "Let's set things up." : "Open a folder to start a workspace."}
            </p>
          </div>
        </header>

        <Show when={settingUp()}>
          <GettingStarted
            request={{ step: 0, machine: LOCAL_BACKEND_ID }}
            onDone={() => setSettingUp(false)}
            escapeSkips={false}
          />
        </Show>
        <Show when={!settingUp()}>
          <div class="welcome-actions">
            <button
              type="button"
              class="welcome-open ui-button ui-button-xl ui-button-primary"
              onClick={() =>
                listsFolders ? void pickFolderHere() : menuAction({ action: "open-folder" })
              }
            >
              <span class="ui-icon" aria-hidden="true">
                <FolderOpen />
              </span>
              <span>Open Folder…</span>
            </button>
            <Show when={!listsFolders}>
              <button
                type="button"
                class="welcome-open ui-button ui-button-xl"
                onClick={() => void openRemoteFolder()}
              >
                <span class="ui-icon" aria-hidden="true">
                  <Cloud />
                </span>
                <span>Open Remote Folder…</span>
              </button>
            </Show>
            <button
              type="button"
              class="welcome-setup ui-button ui-button-xl"
              onClick={() => setSettingUp(true)}
            >
              <span class="ui-icon" aria-hidden="true">
                <Sparkles />
              </span>
              <span>Getting Started</span>
            </button>
          </div>

          <Show when={!listsFolders}>
            <section class="welcome-recent">
              <h2 class="welcome-recent-label ui-section-label">Recent</h2>
              <Show
                when={recents.length > 0}
                fallback={
                  <p class="welcome-empty">No recent folders yet — open one to get started.</p>
                }
              >
                <ul class="welcome-list">
                  <For each={recents}>
                    {({ key, label, folder, machine }) => (
                      <li>
                        <button
                          type="button"
                          class="welcome-row ui-row ui-row-stack"
                          onClick={() => menuAction({ action: "open-recent", key })}
                        >
                          {machine === null ? (
                            <FolderClosed class="welcome-row-icon" aria-hidden="true" />
                          ) : (
                            <Cloud class="welcome-row-icon" aria-hidden="true" />
                          )}
                          <span class="welcome-row-text ui-row-text">
                            <span class="welcome-row-name">{label}</span>
                            <span class="welcome-row-path">
                              {machine === null ? folder : `${machine}: ${folder}`}
                            </span>
                          </span>
                          <ArrowRight class="welcome-row-go" aria-hidden="true" />
                        </button>
                      </li>
                    )}
                  </For>
                </ul>
              </Show>
            </section>
          </Show>
        </Show>
      </main>
    </div>
  );
}
