import { createSignal } from "solid-js";
import { homeFeature, log, registerHostFeature } from "../bridge";
import { registerCapturedCommand, registerCommand } from "../commands/registry";
import { CommandIds, type CommandResult } from "../commands/types";
import { notify } from "../notify/notify";

export type DesktopUpdateChannel = "Stable" | "Latest";

export interface DesktopInstallOffer {
  id: string;
  channel: DesktopUpdateChannel;
  build: number;
}

export interface DesktopUpdateStatus {
  installedBuild: number;
  installedVersion: string;
  mode: "Ask" | "Always" | "Off";
  channel: DesktopUpdateChannel;
  phase: "Idle" | "UpToDate" | "Waiting" | "Available" | "Failed";
  eligibleBuild: number | null;
  newestBuild: number | null;
  workerCeiling: number | null;
  isChecking: boolean;
  detail: string | null;
  downloadingBuild: number | null;
  readyToInstall: DesktopInstallOffer | null;
  downloadError: string | null;
  installRecovery: { destination: string; instructions: string } | null;
  manualReleaseUrl: string | null;
  installOnQuit: "None" | "Once" | "Always";
  ignoreServerVersions: boolean;
}

declare global {
  interface Window {
    __WEAVIE_DESKTOP_UPDATES__?: DesktopUpdateStatus;
  }
}

export interface DesktopUpdateReview {
  action: "restart" | "nextQuit" | "always";
  offer: DesktopInstallOffer;
}

export interface DesktopRestartReview {
  id: string;
  risks: { workspace: string; session: string; reason: string }[];
}

const initial = window.__WEAVIE_DESKTOP_UPDATES__;
const [status, setStatus] = createSignal<DesktopUpdateStatus | null>(initial ?? null);
export const desktopUpdateStatus = status;
export const [desktopUpdateReview, setDesktopUpdateReview] =
  createSignal<DesktopUpdateReview | null>(null);
const [recoveryRequest, setRecoveryRequest] = createSignal(0);
export const desktopUpdateRecoveryRequest = recoveryRequest;

registerHostFeature((connection) => {
  if (!connection.isLocal || initial === undefined) return;
  const feature = connection.host.feature("desktopUpdates");
  let received = false;
  const stop = new AbortController();
  const stopReview = feature.handle("reviewWindow", () => ({}));
  const stopOutcome = feature.handle(
    "installOutcome",
    (notice: { id: string; installedBuild: number | null; error: string | null }) => {
      if (document.visibilityState !== "visible") return { shown: false };
      if (notice.installedBuild !== null) {
        const installed = `Weavie desktop updated to build ${notice.installedBuild}`;
        if (notice.error === null) notify("info", installed, notice.id);
        else notify("warn", `${installed}. ${notice.error}`, notice.id);
      } else if (notice.error !== null) {
        notify("error", notice.error, notice.id, {
          label: "Manual Download",
          run: () =>
            void feature.request("openRelease", {}).catch((error: unknown) => {
              notify("error", String(error), "desktop-update-release");
            }),
        });
      }
      return { shown: true };
    },
  );
  const stopRejected = feature.on<{ message: string; reviewAgain: boolean; showRecovery: boolean }>(
    "restartRejected",
    (rejection) => {
      if (rejection.showRecovery) {
        setRecoveryRequest((current) => current + 1);
        return;
      }
      notify(rejection.reviewAgain ? "warn" : "error", rejection.message, "desktop-update-restart");
      const offer = status()?.readyToInstall;
      if (rejection.reviewAgain && offer != null && desktopUpdateReview() === null) {
        setDesktopUpdateReview({ action: "restart", offer });
      }
    },
  );
  const off = feature.on<DesktopUpdateStatus>("changed", (snapshot) => {
    received = true;
    setStatus(snapshot);
  });
  void feature.request<DesktopUpdateStatus>("status", {}, stop.signal).then(
    (snapshot) => {
      if (!received && !stop.signal.aborted) setStatus(snapshot);
    },
    (error: unknown) => {
      if (!stop.signal.aborted) log("warn", String(error));
    },
  );
  return () => {
    stop.abort();
    stopReview();
    stopOutcome();
    stopRejected();
    off();
    setStatus(null);
    setDesktopUpdateReview(null);
  };
});

export function surfaceDesktopInstallOutcome(ready: Promise<unknown>): void {
  if (initial === undefined) return;
  void ready.then(
    () => {
      const report = (): void => {
        if (document.visibilityState !== "visible") return;
        requestAnimationFrame(() => {
          if (document.visibilityState !== "visible") return;
          void homeFeature("desktopUpdates")
            .request("usableStartup", {})
            .catch((error: unknown) => {
              notify(
                "error",
                `Could not finish desktop update recovery. ${String(error)}`,
                "desktop-update-cleanup",
              );
            });
        });
      };
      document.addEventListener("visibilitychange", report);
      report();
    },
    () => {
      // The workspace already reports its own startup failure.
    },
  );
}

export function checkDesktopUpdate(): Promise<DesktopUpdateStatus> {
  return homeFeature("desktopUpdates").request<DesktopUpdateStatus>("check", {});
}

export function downloadDesktopUpdate(
  channel: DesktopUpdateChannel,
  build: number,
): Promise<DesktopUpdateStatus> {
  return homeFeature("desktopUpdates").request<
    DesktopUpdateStatus,
    Pick<DesktopInstallOffer, "channel" | "build">
  >("download", { channel, build });
}

export function scheduleDesktopUpdate(channel: DesktopUpdateChannel): Promise<DesktopUpdateStatus> {
  return homeFeature("desktopUpdates").request<
    DesktopUpdateStatus,
    { channel: DesktopUpdateChannel }
  >("nextQuit", { channel });
}

export function reviewDesktopRestart(
  offer: DesktopInstallOffer,
  signal: AbortSignal,
): Promise<DesktopRestartReview> {
  return homeFeature("desktopUpdates").request<DesktopRestartReview, DesktopInstallOffer>(
    "reviewRestart",
    offer,
    signal,
  );
}

export async function confirmDesktopRestart(
  reviewId: string,
): Promise<DesktopRestartReview | null> {
  const result = await homeFeature("desktopUpdates").request<
    { review: DesktopRestartReview | null },
    { reviewId: string }
  >("requestRestart", { reviewId });
  return result.review;
}

export async function confirmDesktopUpdateConsent(
  action: "nextQuit" | "always",
  channel: DesktopUpdateChannel,
): Promise<void> {
  if (action === "nextQuit") {
    await scheduleDesktopUpdate(channel);
  } else {
    await homeFeature("settings").request<unknown, { key: string; value: string }>("set", {
      key: "updates.mode",
      value: "Always",
    });
  }
}

export function registerDesktopUpdateCommands(): Array<() => void> {
  if (initial === undefined) return [];
  return [
    registerCommand(CommandIds.checkDesktopUpdate, async () =>
      checkResult(await checkDesktopUpdate()),
    ),
    registerCommand(CommandIds.openDesktopReleasePage, async () => {
      await homeFeature("desktopUpdates").request("openRelease", {});
      return { ok: true };
    }),
    registerCapturedCommand(CommandIds.downloadDesktopUpdate, () => {
      const selected = desktopUpdateStatus();
      return async () => {
        if (selected?.eligibleBuild == null)
          throw new Error("No desktop update is eligible to download.");
        const result = await downloadDesktopUpdate(selected.channel, selected.eligibleBuild);
        return result.downloadError === null
          ? checkResult(result)
          : { ok: false, error: result.downloadError, data: result };
      };
    }),
    reviewCommand(CommandIds.restartDesktopForUpdate, "restart"),
    reviewCommand(CommandIds.desktopUpdateOnNextQuit, "nextQuit"),
    reviewCommand(CommandIds.alwaysInstallDesktopUpdates, "always"),
  ];
}

function checkResult(result: DesktopUpdateStatus): CommandResult {
  if (result.phase === "Failed") {
    return {
      ok: false,
      error: result.detail ?? "Could not check for desktop updates.",
      data: result,
    };
  }
  if (result.installRecovery !== null) {
    return { ok: true, message: "Update blocked by installation permissions.", data: result };
  }
  const message =
    result.readyToInstall !== null
      ? `Desktop build ${result.readyToInstall.build} is ready to install.`
      : (result.detail ??
        (result.eligibleBuild !== null
          ? `Desktop build ${result.eligibleBuild} is available.`
          : "Weavie desktop is up to date."));
  return { ok: true, message, data: result };
}

function reviewCommand(id: string, action: DesktopUpdateReview["action"]): () => void {
  return registerCapturedCommand(id, () => {
    const selected = desktopUpdateStatus();
    const offer = selected?.readyToInstall;
    return () => {
      if (desktopUpdateReview() !== null) return { ok: false, cancelled: true };
      if (offer == null || offer.id !== desktopUpdateStatus()?.readyToInstall?.id)
        throw new Error(
          "The ready desktop update changed. Check the current offer before installing.",
        );
      if (action !== "restart" && desktopUpdateStatus()?.mode !== "Ask")
        throw new Error("Installation choices on quit are available in Ask mode.");
      if (action !== "restart" && desktopUpdateStatus()?.installRecovery != null)
        throw new Error("Update blocked by installation permissions.");
      setDesktopUpdateReview({ action, offer });
      return { ok: true };
    };
  });
}
