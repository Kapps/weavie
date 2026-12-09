import type { Accessor } from "solid-js";
import { createConfirmRequest } from "../chrome/confirm-request";
import { confirm } from "../chrome/confirmation";
import { CommandIds, type CommandResult } from "../commands/types";
import type { SessionAddress } from "../messaging/message-envelope";
import type { ScriptRefusal, ScriptSummary } from "../messaging/protocol-types";
import { type AgentBackgroundItem, runningBackgroundOf } from "./agent-background-store";
import { scheduleText } from "./script-format";

/** How the user answered: stop the work, keep it, or it finished while they looked. */
export type StopChoice = "stop" | "keep" | "finished";

/** One running item as a host refusal lists it. */
export interface BackgroundWorkSummary {
  name: string;
  type: string;
  state: string;
  startedAtMs: number;
}

interface StopRequest {
  confirmLabel: string;
  /** What the host refused over, shown until the live list has caught up with it. */
  refused: BackgroundWorkSummary[];
  /** The work still running now; null once its session is gone. */
  running: Accessor<AgentBackgroundItem[] | null>;
}

const [request, ask] = createConfirmRequest<StopRequest, StopChoice>("keep");

/** The pending "Stop background work?" question, if any. */
export const backgroundStopRequest = request;

// The confirm button names what proceeding does; only these actions stop background work.
const confirmLabels = new Map<string, string>([
  [CommandIds.unloadSession, "Stop and unload"],
  [CommandIds.deleteSession, "Stop and delete"],
  [CommandIds.recreateSession, "Stop and recreate"],
  [CommandIds.reloadSession, "Stop and reload"],
  [CommandIds.restartAgent, "Stop and restart"],
  [CommandIds.clearAgentConversation, "Stop and clear"],
  [CommandIds.rewindAgentConversation, "Stop and rewind"],
  [CommandIds.exit, "Stop and exit"],
]);

/** Asks whether the action `commandId` may stop the `refused` work, following it live through `running`. */
export function confirmStopBackgroundWork(
  commandId: string,
  refused: BackgroundWorkSummary[],
  running: Accessor<AgentBackgroundItem[] | null>,
): Promise<StopChoice> {
  const confirmLabel = confirmLabels.get(commandId);
  if (confirmLabel === undefined) throw new Error(`${commandId} does not stop background work.`);
  return ask({ confirmLabel, refused, running });
}

/** Whether the confirm has nothing left to ask: its session is gone, or the live list caught up and emptied. */
export function stopQuestionMoot(
  running: AgentBackgroundItem[] | null,
  caughtUp: boolean,
): boolean {
  return running === null || (caughtUp && running.length === 0);
}

interface BackgroundRefusal {
  session: SessionAddress;
  backgroundWork: BackgroundWorkSummary[];
}

// A refusal's data names its session and lists what refused under `list`.
function refusalOf<T extends { session: SessionAddress }>(
  result: CommandResult,
  list: keyof T,
): T | null {
  const data = result.data as Partial<Record<keyof T, unknown>> | undefined;
  return !result.ok && data?.session !== undefined && Array.isArray(data[list])
    ? (data as T)
    : null;
}

/** The session and work a host refusal names, or null when the result is not a background-work refusal. */
export const backgroundRefusal = (result: CommandResult): BackgroundRefusal | null =>
  refusalOf<BackgroundRefusal>(result, "backgroundWork");

/** The live scripts a host refusal names, or null when the result is not a script refusal. */
export const scriptRefusal = (result: CommandResult): ScriptRefusal | null =>
  refusalOf<ScriptRefusal>(result, "scripts");

const pauseScripts = (scripts: ScriptSummary[]): Promise<boolean> =>
  confirm({
    title: "Pause scripts?",
    body: `Unloading pauses these until the session is loaded again: ${scripts
      .map((script) => `${script.name} (${scheduleText(script.everySeconds)})`)
      .join(", ")}.`,
    confirmLabel: "Pause and unload",
    destructive: true,
  });

/**
 * Turns a host refusal into its confirm: running work follows the refused session live, and live scripts are listed.
 * Consent re-runs with that refusal's flag, and the re-run is guarded again, so a second refusal adds its own flag;
 * work that finishes meanwhile re-runs without consent, so anything started since is asked about again.
 */
export async function guardBackgroundWork(
  commandId: string,
  backendId: string,
  result: Promise<CommandResult>,
  args: unknown,
  run: (args: unknown) => Promise<CommandResult>,
): Promise<CommandResult> {
  const first = await result;
  const again = (flag: string) => {
    const consented = { ...(args as object | undefined), [flag]: true };
    return guardBackgroundWork(commandId, backendId, run(consented), consented, run);
  };
  const scripts = scriptRefusal(first);
  if (scripts !== null)
    return (await pauseScripts(scripts.scripts))
      ? again("pauseScripts")
      : { ok: false, cancelled: true };
  const refusal = backgroundRefusal(first);
  if (refusal === null) return first;
  const choice = await confirmStopBackgroundWork(commandId, refusal.backgroundWork, () =>
    runningBackgroundOf(backendId, refusal.session),
  );
  if (choice === "keep") return { ok: false, cancelled: true };
  if (choice === "finished") return guardBackgroundWork(commandId, backendId, run(args), args, run);
  return again("stopBackgroundWork");
}
