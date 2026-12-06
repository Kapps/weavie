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

export function mostUrgentLimit(limits: readonly AgentUsageLimit[]): AgentUsageLimit | undefined {
  let warning: AgentUsageLimit | undefined;
  for (const limit of limits) {
    if (limit.status === "exhausted") return limit;
    if (
      limit.status === "warning" &&
      (!warning || (limit.usedPercent ?? -1) > (warning.usedPercent ?? -1))
    ) {
      warning = limit;
    }
  }
  return warning;
}
