import { type Accessor, createSignal } from "solid-js";
import { LOCAL_BACKEND_ID, registerHostFeature } from "../bridge";
import type { CommandResult } from "../commands/types";
import { notify } from "../notify/notify";
import { createConfirmRequest } from "./confirm-request";

/** What a pending update waits on, and what Restart Now refuses over until told to interrupt it. */
interface UpdateRefusal {
  holds: UpdateHold[];
  manual: boolean;
}

/** What each reason a session gives for not restarting reads as. */
export const holdReasonText = {
  working: "Claude is working",
  "needs-input": "Claude awaits input",
  "shell-job": "shell job running",
  "waiting-on-task": "waiting on a scheduled task",
  "worktree-setup": "worktree setup running",
  "worktree-teardown": "worktree cleanup running",
  "recent-input": "recent keyboard input",
  terminal: "terminal open",
} as const;
export type HoldReason = keyof typeof holdReasonText;
export const holdText = (hold: UpdateHold): string =>
  `${hold.session}: ${holdReasonText[hold.reason]}`;

/** A restart to confirm, with the work it would end; `ending` follows that work live. */
const [restartRequest, askRestart] = createConfirmRequest<
  { title: string; warning: string; ending: Accessor<string[]> },
  boolean
>(false);

export { askRestart, restartRequest as updateRestartRequest };

/** Turns the host's refusal to restart over running work into the confirm; consent re-runs with `interrupt`. */
export async function guardUpdateRestart(
  backendId: string,
  result: Promise<CommandResult>,
  args: unknown,
  run: (args: unknown) => Promise<CommandResult>,
): Promise<CommandResult> {
  const first = await result;
  const refused = (first.data as Partial<UpdateRefusal> | undefined)?.holds;
  if (first.ok || !Array.isArray(refused)) return first;
  // The refusal is newer than the holds pushed before it, and older than any pushed after.
  const pushed = updateStateOf(backendId).holds;
  const ending = () => {
    const latest = updateStateOf(backendId).holds;
    return (latest === null || latest === pushed ? refused : latest)
      .filter((hold) => hold.reason !== "recent-input")
      .map(holdText);
  };
  const interrupt =
    ending().length === 0 ||
    (await askRestart({
      title: "Restart and end this work?",
      warning:
        "Restarting ends running turns, worktree setups, scheduled wake-ups and terminals. They won't resume.",
      ending,
    }));
  return interrupt
    ? run({ ...(args as object | undefined), interrupt: true })
    : { ok: false, cancelled: true };
}

export type UpdateHold = {
  session: string;
  reason: Exclude<HoldReason, "terminal">;
};

export interface UpdateState {
  holds: UpdateHold[] | null;
  restarting: boolean;
  pending: boolean;
  /** The update waits for Restart Now alone; it never applies on its own. */
  manual: boolean;
}

const UPDATED_KEY = "weavie-updated-to";
const UPDATE_TOAST_KEY = "weavie-update-ready";
// The identity Directory.Build.props stamps on any build release.yml didn't allocate; it says nothing about protocol.
const DEV_BUILD = "0.1.0.0";
const EMPTY: UpdateState = { holds: null, restarting: false, pending: false, manual: false };
const [states, setStates] = createSignal(new Map<string, UpdateState>());
const [builds, setBuilds] = createSignal(new Map<string, string>());

function notifyUpdated(buildNumber: string): void {
  notify("info", `Weavie updated to build ${buildNumber}.`);
}

function updateState(backendId: string, update: (state: UpdateState) => UpdateState): void {
  setStates((previous) => {
    const next = new Map(previous);
    next.set(backendId, update(next.get(backendId) ?? EMPTY));
    return next;
  });
}

registerHostFeature((connection) => {
  let buildNumber: string | null = null;
  const feature = connection.host.feature("updates");
  const offPending = feature.on<UpdateRefusal>("pending", ({ holds, manual }) => {
    updateState(connection.id, (state) => {
      if (!state.pending) {
        notify(
          "info",
          manual
            ? "Update ready — restart to apply it."
            : "Update ready — it'll apply once your workspace is quiet.",
          `${UPDATE_TOAST_KEY}:${connection.id}`,
        );
      }
      return { holds, restarting: false, pending: true, manual };
    });
  });
  const offRestarting = feature.on("restarting", () => {
    updateState(connection.id, (state) => ({ ...state, restarting: true }));
  });
  const offHello = connection.onHello((hello) => {
    const previousBuildNumber = buildNumber;
    buildNumber = hello.buildNumber;
    setBuilds((previous) => new Map(previous).set(connection.id, hello.buildNumber));
    if (connection.isLocal) {
      const boot = window.__WEAVIE_SHELL__?.buildNumber;
      if (boot !== undefined && boot !== "" && hello.buildNumber !== boot) {
        window.sessionStorage.setItem(UPDATED_KEY, hello.buildNumber);
        window.location.reload();
        return;
      }
    }
    updateState(connection.id, (state) => {
      if (previousBuildNumber !== null && hello.buildNumber !== previousBuildNumber) {
        if (!connection.isLocal && (state.pending || state.restarting)) {
          notifyUpdated(hello.buildNumber);
        }
        return EMPTY;
      }
      if (state.restarting) {
        notify(
          "warn",
          "The update didn't apply — the worker is back on the same build (it may have been rolled back). Check the runner page.",
        );
        return EMPTY;
      }
      return { ...state, holds: null, restarting: false };
    });
  });
  return () => {
    offPending();
    offRestarting();
    offHello();
    setStates((previous) => {
      const next = new Map(previous);
      next.delete(connection.id);
      return next;
    });
    setBuilds((previous) => {
      const next = new Map(previous);
      next.delete(connection.id);
      return next;
    });
  };
});

/**
 * The builds a remote backend and this client run when they differ. Weavie ships its host and client
 * together, so a backend on another build speaks a different protocol: its features go missing rather than
 * degrade, and the user has to be told which side to update.
 */
export function backendBuildMismatch(
  backendId: string,
): { client: string; backend: string } | null {
  const known = builds();
  const client = known.get(LOCAL_BACKEND_ID);
  const backend = known.get(backendId);
  return backendId !== LOCAL_BACKEND_ID &&
    client !== undefined &&
    backend !== undefined &&
    client !== backend &&
    client !== DEV_BUILD &&
    backend !== DEV_BUILD
    ? { client, backend }
    : null;
}

export function surfacePostUpdateNotice(): void {
  const updatedTo = window.sessionStorage.getItem(UPDATED_KEY);
  if (updatedTo !== null) {
    window.sessionStorage.removeItem(UPDATED_KEY);
    notifyUpdated(updatedTo);
  }
}

/** A backend's update episode: what holds it, whether one is ready, and whether it is restarting now. */
export const updateStateOf = (backendId: string): UpdateState => states().get(backendId) ?? EMPTY;
