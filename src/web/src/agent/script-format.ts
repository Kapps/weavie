import type { ScriptDetail, ScriptRun } from "../messaging/protocol-types";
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
  /** "failed · exit 2 · 30/11/2026, 10:02:00 · 4s". */
  summary: string;
  output: string;
  /** "Last 64 KB of 1.2 MB" once earlier output was dropped. */
  truncated: string | null;
  calls: ScriptRun["calls"];
  wakes: string[];
}

function truncatedNote(run: ScriptRun): string {
  const kept = new TextEncoder().encode(run.output).length;
  return `Last ${byteSize(kept)} of ${byteSize(kept + run.droppedBytes)}`;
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
      ]
        .filter((part) => part !== null)
        .join(" · "),
      output: run.output,
      truncated: run.droppedBytes > 0 ? truncatedNote(run) : null,
      calls: run.calls,
      wakes: run.wakes,
    }))
    .reverse();
}
