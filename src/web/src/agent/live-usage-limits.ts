import type { AgentUsageLimit } from "../bridge";

/** Publish the provider's active windows again whenever one resets, even on an idle session. */
export function observeLiveLimits(
  limits: readonly AgentUsageLimit[],
  publish: (live: AgentUsageLimit[]) => void,
): () => void {
  let timer: ReturnType<typeof setTimeout>;
  function refresh(): void {
    const now = Date.now();
    const live = limits.filter((limit) => limit.resetsAtMs === null || limit.resetsAtMs > now);
    publish(live);
    const nextReset = Math.min(...live.map((limit) => limit.resetsAtMs ?? Infinity));
    if (Number.isFinite(nextReset)) {
      // Browser timers take a signed 32-bit delay. Recheck longer windows in chunks.
      timer = setTimeout(refresh, Math.min(nextReset - now, 2_147_483_647));
    }
  }
  refresh();
  return () => clearTimeout(timer);
}

const amberAt = 75;
const redAt = 95;
const red = "var(--agent-usage-red)";

export function usageCircle(
  limits: readonly AgentUsageLimit[],
  contextPercent: number,
): { color: string; fillPercent: number } {
  if (limits.length === 0) return { color: "var(--accent)", fillPercent: contextPercent };
  let used = 0;
  for (const limit of limits) {
    const percent = limit.usedPercent ?? 0;
    if (limit.status === "exhausted" || percent >= 100) {
      return { color: red, fillPercent: 100 };
    }
    used = Math.max(used, percent, limit.status === "warning" ? amberAt : 0);
  }
  return { color: quotaColor(used), fillPercent: contextPercent };
}

function quotaColor(used: number): string {
  if (used === 0) return "var(--ok)";
  if (used === amberAt) return "var(--warn)";
  if (used >= redAt) return red;
  return used < amberAt
    ? `color-mix(in oklab, var(--ok), var(--warn) ${(used / amberAt) * 100}%)`
    : `color-mix(in oklab, var(--warn), ${red} ${((used - amberAt) / (redAt - amberAt)) * 100}%)`;
}
