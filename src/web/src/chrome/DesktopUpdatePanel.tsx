import { type JSX, Show } from "solid-js";
import { liveKeyHint } from "../commands/keys-live";
import { CommandIds } from "../commands/types";
import type { DesktopUpdateStatus } from "./desktop-update-store";

export function DesktopUpdatePanel(props: {
  status: () => DesktopUpdateStatus;
  run: (id: string) => void;
}): JSX.Element {
  const state = props.status;
  const ready = () => state().readyToInstall;
  const serverLimited = () => {
    const { workerCeiling, newestBuild, installedBuild } = state();
    return (
      workerCeiling !== null &&
      newestBuild !== null &&
      newestBuild > Math.max(workerCeiling, installedBuild)
    );
  };
  const canDownload = () =>
    state().phase === "Available" &&
    state().eligibleBuild !== null &&
    state().downloadingBuild === null &&
    ready()?.build !== state().eligibleBuild &&
    (state().mode === "Off" || state().downloadError !== null);
  const checkLabel = () => (state().phase === "Failed" ? "Retry Check" : "Check for Updates");

  return (
    <div class="desktop-update-card-body">
      <div role="status" aria-live="polite" aria-atomic="true" class="desktop-update-status">
        <span class="desktop-update-build">
          Build {state().installedBuild}
          <Show when={ready()}>{(offer) => ` → ${offer().build}`}</Show>
          <span class="desktop-update-channel">{state().channel}</span>
        </span>
        <Show when={state().phase !== "Failed" || ready() || state().installRecovery !== null}>
          <span classList={{ "desktop-update-error": state().installRecovery !== null }}>
            {statusText(state())}
          </span>
        </Show>
        <Show when={state().phase === "Failed"}>
          <span class="desktop-update-error">
            {state().detail ?? "Could not check for desktop updates."}
          </span>
        </Show>
        <Show when={state().installRecovery}>
          {(recovery) => (
            <>
              <code class="desktop-update-destination">{recovery().destination}</code>
              <p class="desktop-update-note">{recovery().instructions}</p>
            </>
          )}
        </Show>
        <Show when={ready() && state().downloadingBuild !== null}>
          <span>Downloading build {state().downloadingBuild}…</span>
        </Show>
        <Show when={state().downloadError}>
          {(error) => <span class="desktop-update-error">{error()}</span>}
        </Show>
      </div>
      <Show when={serverLimited()}>
        <p class="desktop-update-note">
          Stable updates are limited to server build {state().workerCeiling}. To ignore the limit,
          change <code>updates.ignoreServerVersions</code> in device settings.
        </p>
      </Show>
      <Show when={ready()}>
        <div class="desktop-update-actions ui-button-group">
          <UpdateButton
            id={CommandIds.restartDesktopForUpdate}
            label={
              state().installRecovery !== null
                ? "Retry Install"
                : state().mode === "Off"
                  ? "Install and Restart"
                  : "Restart to Update"
            }
            primary
            run={props.run}
          />
          <Show
            when={
              state().mode === "Ask" &&
              state().installOnQuit !== "Once" &&
              state().installRecovery === null
            }
          >
            <UpdateButton
              id={CommandIds.desktopUpdateOnNextQuit}
              label="Install on Next Quit"
              run={props.run}
            />
          </Show>
        </div>
        <Show when={state().mode === "Ask" && state().installRecovery === null}>
          <UpdateButton
            id={CommandIds.alwaysInstallDesktopUpdates}
            label="Always install on quit"
            link
            run={props.run}
          />
        </Show>
      </Show>
      <div class="desktop-update-tools">
        <Show when={canDownload()}>
          <UpdateButton
            id={CommandIds.downloadDesktopUpdate}
            label={`${state().downloadError === null ? "Download" : "Retry Download"}${ready() ? ` build ${state().eligibleBuild}` : ""}`}
            primary={!ready()}
            run={props.run}
          />
        </Show>
        <UpdateButton
          id={CommandIds.checkDesktopUpdate}
          label={checkLabel()}
          primary={!ready() && !canDownload()}
          busy={state().isChecking}
          run={props.run}
        />
        <Show when={state().manualReleaseUrl}>
          {(url) => (
            <a
              class="ui-link-button"
              href={url()}
              title={`Manual Download${liveKeyHint(CommandIds.openDesktopReleasePage)}`}
              onClick={(event) => {
                event.preventDefault();
                props.run(CommandIds.openDesktopReleasePage);
              }}
            >
              Manual Download
            </a>
          )}
        </Show>
      </div>
    </div>
  );
}

function statusText(state: DesktopUpdateStatus): string {
  if (state.installRecovery !== null) return "Update blocked by installation permissions";
  if (state.phase === "Waiting") return state.detail ?? "Waiting for an eligible desktop update.";
  if (state.readyToInstall !== null) {
    if (state.installOnQuit === "Once") return "Scheduled for next quit";
    if (state.installOnQuit === "Always") return "Installs automatically on quit";
    return "Ready to install";
  }
  if (state.downloadingBuild !== null) return `Downloading build ${state.downloadingBuild}…`;
  if (state.isChecking) return "Checking for updates…";
  if (state.detail !== null) return state.detail;
  if (state.eligibleBuild !== null) return `Build ${state.eligibleBuild} available`;
  if (state.phase === "UpToDate") return "Weavie is up to date";
  return state.mode === "Off" ? "Automatic updates are off" : "No desktop update checked yet";
}

function UpdateButton(props: {
  id: string;
  label: string;
  run: (id: string) => void;
  primary?: boolean;
  busy?: boolean;
  link?: boolean;
}): JSX.Element {
  return (
    <button
      type="button"
      class={props.link ? "ui-link-button" : "ui-button"}
      classList={{ "ui-button-primary": props.primary === true }}
      data-update-primary={props.primary ? "" : undefined}
      aria-disabled={props.busy || undefined}
      title={`${props.label}${liveKeyHint(props.id)}`}
      onClick={() => {
        if (!props.busy) props.run(props.id);
      }}
    >
      {props.label}
    </button>
  );
}
