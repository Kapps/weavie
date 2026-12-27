import { createSignal } from "solid-js";
import { backendName, homeFeature, isBrowserHostedShell, registerHostFeature } from "../bridge";
import { setContext } from "../commands/context";
import { registerCommand } from "../commands/registry";
import { CommandIds, desktopUpdateCommands } from "../commands/types";
import { notify } from "../notify/notify";
import { askRestart, type HoldReason, holdReasonText } from "./update-store";

export interface UpdateBuild {
  version: string;
  build: number;
}

/** This device's own Weavie app: what it runs, and what its updater is doing about a newer build. */
export interface DesktopUpdate {
  installed: UpdateBuild;
  mode: "ask" | "always" | "off";
  channel: "stable" | "latest";
  /** Why this copy can't update itself, or null when it can. */
  blocked: string | null;
  work: "idle" | "checking" | "downloading" | "preparing";
  /** Whether a check has answered since Weavie started. */
  checked: boolean;
  available: UpdateBuild | null;
  ready: UpdateBuild | null;
  /** The newest build, while every one of `servers` runs an older one. */
  held: UpdateBuild | null;
  /** The names of the servers with loaded sessions. */
  servers: string[];
  failure: string | null;
  onQuit: boolean;
}

interface RestartRisk {
  window: string;
  session: string;
  reason: HoldReason;
}
interface RestartReview {
  restarting: boolean;
  target: UpdateBuild;
  risks: RestartRisk[];
}

const [update, setUpdate] = createSignal<DesktopUpdate | null>(null);
const [open, setOpen] = createSignal(false);

/** Null where the page isn't shown by an installed desktop app. */
export const desktopUpdate = update;
export const desktopUpdateOpen = open;
export const setDesktopUpdateOpen = setOpen;

export const buildName = (build: UpdateBuild): string => `${build.version}.${build.build}`;

/** What this device's updater is doing, as the icon's tooltip and the card's title. */
export function desktopUpdateTitle(state: DesktopUpdate): string {
  if (state.work === "preparing") return "Preparing restart";
  if (state.ready !== null) {
    return state.onQuit || state.mode === "always" ? "Installs on next restart" : "Update ready";
  }
  if (state.work === "checking") return "Checking for updates";
  if (state.work === "downloading") return "Downloading update";
  if (state.failure !== null) return state.available === null ? "Check failed" : "Update failed";
  if (state.available !== null) return "Update available";
  if (state.held !== null) return "Update waiting";
  if (state.checked) return "Up to date";
  return state.mode === "off" ? "Automatic updates off" : "Not checked yet";
}

/** The servers, one of which has to update before this device can; empty when nothing waits for them. */
export const desktopUpdateWaitsFor = (state: DesktopUpdate): string[] =>
  state.held !== null && state.ready === null && state.available === null ? state.servers : [];

/** Whether the icon stands out: for a new build the user can act on, or one that couldn't be fetched. */
export function desktopUpdateAttention(state: DesktopUpdate): "update" | "failed" | undefined {
  if (state.ready !== null) return "update";
  if (state.available === null || state.work !== "idle") return undefined;
  return state.failure === null ? "update" : "failed";
}

const show = (state: DesktopUpdate | null): void => {
  setUpdate(state);
  setContext("desktopUpdates", state !== null);
};

registerHostFeature((connection) => {
  // A browser tab's home is the server it views, which updates through its runner.
  if (isBrowserHostedShell()) return;
  if (connection.isLocal) {
    return connection.host.feature("desktopUpdate").on<DesktopUpdate>("state", show);
  }
  const report = (build: number | null): void =>
    homeFeature("desktopUpdate").publish("server", {
      server: connection.id,
      name: backendName(connection.id),
      build,
    });
  const off = connection.onCatalog((sessions) => {
    // A dropped connection has no hello; the desktop keeps what this server last ran.
    const build = Number(connection.currentHello?.buildNumber.split(".")[3] ?? Number.NaN);
    // A server built from source has build 0, which says nothing about the releases it matches.
    if (build > 0) report(sessions.some((session) => session.loaded) ? build : null);
  });
  return () => {
    off();
    report(null);
  };
});

function required(): DesktopUpdate {
  return update() ?? fail("Weavie doesn’t update itself on this device.");
}

async function restart(): Promise<boolean> {
  let build = (required().ready ?? fail("No desktop update is ready to install.")).build;
  let accepted: RestartRisk[] = [];
  // The confirmation takes over from the card, which would stay clickable above it.
  setOpen(false);
  for (;;) {
    const review: RestartReview = await homeFeature("desktopUpdate").request("restart", {
      build,
      accepted,
    });
    if (review.restarting) return true;
    const ending = review.risks.map(
      (risk) => `${risk.window} · ${risk.session}: ${holdReasonText[risk.reason]}`,
    );
    if (
      !(await askRestart({
        title: `Update to ${buildName(review.target)}?`,
        warning:
          "Restarting ends running turns, worktree setups, scheduled wake-ups and terminals. They won't resume, and unsent messages may be lost.",
        ending: () => ending,
      }))
    )
      return false;
    build = review.target.build;
    accepted = review.risks;
  }
}

async function openUpdates(): Promise<void> {
  const { state, outcome } = await homeFeature("desktopUpdate").request<{
    state: DesktopUpdate | null;
    outcome: { installed: boolean; message: string } | null;
  }>("open", {});
  show(state);
  if (outcome !== null) notify(outcome.installed ? "info" : "error", outcome.message);
}

/** Called once the page is up, which is what tells the host this copy of Weavie works. */
export function startDesktopUpdates(): Array<() => void> {
  if (!isBrowserHostedShell()) {
    void openUpdates().catch((error: unknown) => notify("error", String(error)));
  }
  const feature = () => homeFeature("desktopUpdate");
  const check = async (download: boolean): Promise<void> => {
    required();
    setOpen(true);
    await feature().request("check", { download });
  };
  return [
    registerCommand(CommandIds.checkDesktopUpdate, () => check(required().mode !== "off")),
    registerCommand(CommandIds.downloadDesktopUpdate, () => check(true)),
    registerCommand(CommandIds.restartDesktopUpdate, restart),
    registerCommand(CommandIds.installDesktopUpdateOnQuit, async (args) => {
      const on = (args as { on?: boolean } | undefined)?.on ?? !required().onQuit;
      await feature().request("installOnQuit", { on });
    }),
    registerCommand(CommandIds.openDesktopReleasePage, async () => {
      required();
      await feature().request("releasePage", {});
    }),
  ];
}

export const isDesktopUpdateCommand = (id: string): boolean => desktopUpdateCommands.has(id);

function fail(message: string): never {
  throw new Error(message);
}
