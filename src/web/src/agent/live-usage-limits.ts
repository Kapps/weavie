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

// The orange stop matches a status-only warning when the provider omits utilization.
const orangeAt = 80;

export function usageQuotaColor(limits: readonly AgentUsageLimit[]): string {
  if (limits.length === 0) return "var(--accent)";
  let used = 0;
  for (const limit of limits) {
    if (limit.status === "exhausted") return "var(--bad)";
    used = Math.max(used, limit.usedPercent ?? (limit.status === "warning" ? orangeAt : 0));
  }
  if (used === 0) return "var(--ok)";
  if (used === orangeAt) return "var(--warn)";
  if (used >= 100) return "var(--bad)";
  return used < orangeAt
    ? `color-mix(in oklab, var(--ok), var(--warn) ${(used / orangeAt) * 100}%)`
    : `color-mix(in oklab, var(--warn), var(--bad) ${((used - orangeAt) / (100 - orangeAt)) * 100}%)`;
}
