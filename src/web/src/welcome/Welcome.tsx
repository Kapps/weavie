import { ArrowRight, FolderClosed, FolderOpen, Sparkles } from "lucide-solid";
import { createSignal, For, type JSX, Show } from "solid-js";
import { hostConnection, LOCAL_BACKEND_ID } from "../bridge";
import { WeavieIcon } from "../chrome/WeavieIcon";
import { GettingStarted } from "../getting-started/GettingStarted";

// The empty-state screen: app mark + wordmark, Getting Started until setup is done, then an Open Folder action and
// the recent-workspaces list. Config arrives as window.__WEAVIE_WELCOME__; the open actions publish `window.menu`
// events the host routes to open-folder / open-recent.
export function Welcome(): JSX.Element {
  const recents = (): string[] => window.__WEAVIE_WELCOME__?.recents ?? [];
  const [settingUp, setSettingUp] = createSignal(
    window.__WEAVIE_WELCOME__?.setupCompleted === false,
  );
  const openFolder = (): void =>
    hostConnection(LOCAL_BACKEND_ID)
      ?.host.feature("window")
      .publish("menu", { action: "open-folder" });
  const openRecent = (path: string): void =>
    hostConnection(LOCAL_BACKEND_ID)
      ?.host.feature("window")
      .publish("menu", { action: "open-recent", path });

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
              onClick={openFolder}
            >
              <span class="ui-icon" aria-hidden="true">
                <FolderOpen />
              </span>
              <span>Open Folder…</span>
            </button>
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

          <section class="welcome-recent">
            <h2 class="welcome-recent-label ui-section-label">Recent</h2>
            <Show
              when={recents().length > 0}
              fallback={
                <p class="welcome-empty">No recent folders yet — open one to get started.</p>
              }
            >
              <ul class="welcome-list">
                <For each={recents()}>
                  {(path) => (
                    <li>
                      <button
                        type="button"
                        class="welcome-row ui-row ui-row-stack"
                        onClick={() => openRecent(path)}
                      >
                        <FolderClosed class="welcome-row-icon" aria-hidden="true" />
                        <span class="welcome-row-text ui-row-text">
                          <span class="welcome-row-name">{folderLeaf(path)}</span>
                          <span class="welcome-row-path">{path}</span>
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
      </main>
    </div>
  );
}

// Leaf folder name for the row title, tolerating either separator and a trailing slash; full path if separatorless.
function folderLeaf(path: string): string {
  const trimmed = path.replace(/[\\/]+$/, "");
  const cut = Math.max(trimmed.lastIndexOf("\\"), trimmed.lastIndexOf("/"));
  return cut >= 0 ? trimmed.slice(cut + 1) || trimmed : trimmed;
}
