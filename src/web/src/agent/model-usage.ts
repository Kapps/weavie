import { createEffect, createSignal, onCleanup } from "solid-js";
import type { ClientSession } from "../bridge";
import { createSessionOwnedResource } from "../messaging/session-owned-state";
import { formatTokenCount } from "./AgentUsageFormat";

export interface UsageFigures {
  tokens: {
    totalTokens: number | null;
    inputTokens: number | null;
    cachedInputTokens: number | null;
    cachedWriteTokens: number | null;
    outputTokens: number | null;
    freshInputTokens: number | null;
    thoughtTokens: number | null;
  };
  coverage: "complete" | "partial" | "unavailable" | "pending";
  cost: { amount: string; currency: string } | null;
  requests: number | null;
  gaps: string[];
  partialComponents: string[];
}

export interface UsageSummary {
  run: string | null;
  visit: number;
  figures: UsageFigures;
  contributors: {
    activity: string;
    provider: string;
    model: string | null;
    count: number;
    figures: UsageFigures;
    lastReading: { tokens: UsageFigures["tokens"] | null; provisional: boolean } | null;
    reportedCosts: { amount: string; currency: string }[];
  }[];
}

interface UsageInspection {
  summary: UsageSummary | null;
  subtotals: { label: string; figures: UsageFigures }[];
  turns: {
    number: number;
    provider: string;
    model: string | null;
    figures: UsageFigures;
    unscopedReading: UsageFigures["tokens"] | null;
  }[];
  timing: {
    visit: { ended: number | null; entry: string };
    periods: { kind: string; start: number; end: number | null }[];
  } | null;
}

const accounts = createSessionOwnedResource(
  (session) => {
    const [read, write] = createSignal<number | null>(null);
    const stop = session.feature("agent").on<number>("spend", write);
    return [read, stop] as const;
  },
  (_session, [, stop]) => stop(),
);

export function usageRevision(session: ClientSession | null): number | null {
  return accounts.get(session)?.[0]() ?? null;
}

/** A closed tooltip receives only revision numbers. Read the selected scope on demand. */
export function inspectUsage(
  session: () => ClientSession | null,
  visible: () => boolean,
  scope: () => { run: string | null; visit: number },
) {
  const [detail, setDetail] = createSignal<UsageInspection>();
  const [status, setStatus] = createSignal("Loading…");
  createEffect(() => {
    const client = session();
    if (!visible() || !client || usageRevision(client) === null) {
      setDetail(undefined);
      return;
    }
    let active = true;
    onCleanup(() => {
      active = false;
    });
    setStatus("Loading…");
    void client
      .feature("agent")
      .request<UsageInspection, { run: string | null; visit: number }>("inspectUsage", scope())
      .then(
        (result) => {
          if (active) {
            setDetail(result);
            setStatus("");
          }
        },
        (error: unknown) => {
          if (active) {
            setDetail(undefined);
            setStatus(`Usage unavailable · ${String(error)}`);
          }
        },
      );
  });
  return { detail, status };
}

export function tokenLabel(figures: UsageFigures | undefined): string {
  const total = figures?.tokens.totalTokens;
  if (total == null || !Number.isSafeInteger(total))
    return figures?.coverage === "pending" ? "Pending" : "Unavailable";
  return figures?.coverage === "complete"
    ? `${formatTokenCount(total)} reported tokens`
    : `At least ${formatTokenCount(total)} tokens`;
}
