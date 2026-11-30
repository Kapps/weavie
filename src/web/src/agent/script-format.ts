import type { ScriptCallUsage, ScriptDetail, ScriptRun } from "../messaging/protocol-types";
import { compactCount } from "./background-format";
import { formatElapsed } from "./turn-progress";

const units: [number, string][] = [
  [3600, "h"],
  [60, "m"],
  [1, "s"],
];

/** "every 2m", "every 1h 30m", or "once": how often a script runs. */
export function scheduleText(everySeconds: number | null): string {
  if (everySeconds === null) return "once";
  let rest = everySeconds;
  const parts = units.flatMap(([size, unit]) => {
    const count = Math.floor(rest / size);
    rest -= count * size;
    return count > 0 ? [`${count}${unit}`] : [];
  });
  return `every ${parts.join(" ") || "0s"}`;
}

/** "350 KB", "1.2 MB": a byte count for a reader. */
export function byteSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  const kb = bytes / 1024;
  return kb < 1024 ? `${Math.round(kb)} KB` : `${(kb / 1024).toFixed(1)} MB`;
}

/** One run as the script tab draws it. */
export interface ScriptRunView {
  outcome: string;
  /** "failed · exit 2 · 30/11/2026, 10:02:00 · 4s", then what its connector calls spent. */
  summary: string;
  output: string;
  /** "Last 64 KB of 1.2 MB" once earlier output was dropped. */
  truncated: string | null;
  /** Each call as "ok · 1503 ms · 27.5k cached · 73 out · $0.0003". */
  calls: { tool: string; text: string }[];
  wakes: string[];
}

function truncatedNote(run: ScriptRun): string {
  const kept = new TextEncoder().encode(run.output).length;
  return `Last ${byteSize(kept)} of ${byteSize(kept + run.droppedBytes)}`;
}

/** "2 in · 27.5k cached · 73 out · $0.0003": what connector calls spent, tokens alone when a cost is missing. */
export function usageText(usages: ScriptCallUsage[]): string | null {
  if (usages.length === 0) return null;
  const sum = (pick: (usage: ScriptCallUsage) => number) =>
    usages.reduce((total, usage) => total + pick(usage), 0);
  const currency = usages[0]!.cost?.currency;
  const priced = usages.every((usage) => usage.cost !== null && usage.cost.currency === currency);
  const cost = Number(sum((usage) => usage.cost?.amount ?? 0).toPrecision(2));
  const tokens = (label: string, pick: (usage: ScriptCallUsage) => number) =>
    sum(pick) === 0 ? [] : [`${compactCount(sum(pick))} ${label}`];
  return [
    ...tokens("in", (usage) => usage.inputTokens),
    ...tokens("cached", (usage) => usage.cachedReadTokens),
    ...tokens("written", (usage) => usage.cachedWriteTokens),
    ...tokens("out", (usage) => usage.outputTokens),
    ...(priced ? [currency === "USD" ? `$${cost}` : `${cost} ${currency}`] : []),
  ].join(" · ");
}

/** A script's kept runs, newest first, timed against `now` while one runs. */
export function scriptRunViews(detail: ScriptDetail, now: number): ScriptRunView[] {
  return detail.runs
    .map((run) => ({
      outcome: run.outcome ?? "running",
      summary: [
        run.outcome ?? "running",
        run.exitCode === null ? null : `exit ${run.exitCode}`,
        new Date(run.startedAtMs).toLocaleString(),
        formatElapsed((run.endedAtMs ?? now) - run.startedAtMs),
        usageText(run.calls.flatMap((call) => (call.usage === null ? [] : [call.usage]))),
      ]
        .filter((part) => part !== null)
        .join(" · "),
      output: run.output,
      truncated: run.droppedBytes > 0 ? truncatedNote(run) : null,
      calls: run.calls.map((call) => ({
        tool: call.tool,
        text: [
          call.ok ? "ok" : "error",
          `${call.durationMs} ms`,
          usageText(call.usage === null ? [] : [call.usage]),
        ]
          .filter((part) => part !== null)
          .join(" · "),
      })),
      wakes: run.wakes,
    }))
    .reverse();
}
