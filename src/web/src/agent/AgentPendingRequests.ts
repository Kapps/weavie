import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";

export function isPendingRequest(entry: AgentTranscriptEntry): boolean {
  return entry.kind === "request" && entry.status === "pending";
}

/** Whether an entry is a pending request or holds one, so it stays in view while its card is collapsed. */
export function hasPendingRequest(entry: AgentTranscriptEntry): boolean {
  return isPendingRequest(entry) || (entry.pendingEntries?.length ?? 0) > 0;
}

/** A retained transcript row can own the keyboard request directly or through a nested conversation. */
export function ownsPendingRequest(entry: AgentTranscriptEntry, key: string): boolean {
  return (
    entry.id === key ||
    entry.pendingEntries?.some((child) => ownsPendingRequest(child, key)) === true
  );
}

export function orderPendingRequests(source: readonly AgentTranscriptEntry[]): {
  entries: AgentTranscriptEntry[];
  pendingRowIndexes: number[];
} {
  const history: AgentTranscriptEntry[] = [];
  const pending: AgentTranscriptEntry[] = [];
  const retained = new Set<string>();
  let prompt: string | undefined;
  for (const original of source) {
    let entry = original;
    if (entry.tone === "user") prompt = entry.id;
    if (entry.conversation !== undefined) {
      if (entry.conversation.transcript().pendingRowIndexes.length > 0) retained.add(entry.id);
    } else if (entry.asideEntries !== undefined) {
      const aside = orderPendingRequests(entry.asideEntries);
      entry = { ...entry, asideEntries: aside.entries };
      if (aside.pendingRowIndexes.length > 0) retained.add(entry.id);
    }
    if (isPendingRequest(entry)) {
      pending.push(prompt === undefined ? entry : { ...entry, promptedBy: prompt });
      retained.add(entry.id);
    } else {
      history.push(entry);
    }
  }
  const entries = [...history, ...pending];
  return {
    entries,
    pendingRowIndexes: entries.flatMap((entry, index) => (retained.has(entry.id) ? [index] : [])),
  };
}
