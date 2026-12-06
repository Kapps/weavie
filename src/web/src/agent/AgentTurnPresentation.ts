import { type Accessor, createMemo, createSignal, mapArray } from "solid-js";
import { type RequestKind, requestKind } from "./AgentPaneMessageFormat";
import type { AgentWorking } from "./AgentPaneModel";
import type { AgentTranscriptEntry, AgentTranscriptSnapshot } from "./AgentPaneTranscriptTypes";
import { isPendingRequest } from "./AgentPendingRequests";
import { emptyTranscript, shareTranscript } from "./AgentTranscriptSnapshot";
import {
  type ProgressDisplay,
  turnLayout,
  visibleTranscript,
  workLine,
} from "./AgentUpdatePresentation";

interface AgentRow {
  entry: AgentTranscriptEntry;
  pending: RequestKind | null;
  running: boolean;
}

interface Turn {
  entries: AgentTranscriptEntry[];
  requests: AgentTranscriptEntry[];
  agents: AgentRow[];
  working: AgentWorking | null;
}

/** The primary pane inserts each disclosure at its turn's work, retaining the journal order of the surrounding rows. */
export function createTurnPresentation(
  source: Accessor<AgentTranscriptSnapshot>,
  display: Accessor<ProgressDisplay>,
  subagents: Accessor<readonly AgentTranscriptEntry[]>,
  working: Accessor<AgentWorking | null>,
) {
  const [expanded, setExpanded] = createSignal<ReadonlySet<string>>(new Set());
  // Each child stream invalidates only its own summary. Transcript placement changes on a state transition.
  const agentRows = mapArray(subagents, (entry) =>
    createMemo<AgentRow, undefined>(
      () => ({
        entry,
        running: entry.subagent?.state === "running",
        pending: entry.conversation!.request?.kind ?? null,
      }),
      undefined,
      { equals: (a, b) => a?.running === b.running && a.pending === b.pending },
    ),
  );
  const transcript = createMemo<AgentTranscriptSnapshot>((previous) => {
    const snapshot = source();
    const mode = display();
    const open = expanded();
    const agents = agentRows();
    const live = working();
    if (mode === "all" && !live && !agents.length && !open.size) return snapshot;
    const turns = new Map<string, Turn>();
    const group = (id: string): Turn => {
      let turn = turns.get(id);
      if (!turn) {
        turn = { entries: [], requests: [], agents: [], working: null };
        turns.set(id, turn);
      }
      return turn;
    };
    let current = "";
    for (const entry of snapshot.entries) {
      const id = entry.turnId ?? (entry.turnStart ? entry.id : current);
      if (isPendingRequest(entry)) group(id).requests.push(entry);
      else {
        if (!entry.conversation) current = id;
        group(id).entries.push(entry);
      }
    }
    for (const read of agents) {
      const agent = read();
      group(agent.entry.turnId ?? "").agents.push(agent);
    }
    if (live !== null) group(live.turnId ?? current).working = live;
    const pending = new Set(snapshot.pendingRowIndexes.map((index) => snapshot.entries[index]!.id));
    const shown = new Map(snapshot.entries.map((entry) => [entry.id, entry]));
    const insert = new Map<number, AgentTranscriptEntry[]>();
    for (const [turnId, turn] of turns) {
      const id = `turn-work:${turnId}`;
      const expanded = open.has(id);
      if (mode === "all" && !turn.working && !turn.agents.length && !expanded) continue;
      // A turn with none of its rows drawn, such as a folded stage's, has a line only while a subagent still works.
      const settled = turn.agents.every((agent) => !agent.running && agent.pending === null);
      if (!turn.entries.length && !turn.requests.length && !turn.working && settled) continue;
      const {
        work,
        shown: visible,
        at,
      } = turnLayout(turn.entries, pending, turn.working !== null, mode);
      if (!work.length && !turn.working && !turn.agents.length) continue;
      for (const entry of [...work, ...turn.requests]) shown.delete(entry.id);
      for (const [index, entry] of visible) shown.set(turn.entries[index]!.id, entry);
      const next = turn.entries[at];
      const last = turn.entries.at(-1) ?? turn.requests[0];
      const position = next
        ? snapshot.entryIndexes.get(next.id)!
        : last
          ? snapshot.entryIndexes.get(last.id)! + 1
          : snapshot.entries.length;
      const rows = turnRows(turn, work, id, expanded, mode, pending);
      insert.set(position, [...(insert.get(position) ?? []), ...rows]);
    }
    const entries: AgentTranscriptEntry[] = [];
    for (const [index, entry] of snapshot.entries.entries()) {
      const rows = insert.get(index);
      if (rows) entries.push(...rows);
      const visible = shown.get(entry.id);
      if (visible) entries.push(visible);
    }
    entries.push(...(insert.get(snapshot.entries.length) ?? []));
    return shareTranscript(previous, visibleTranscript(snapshot, entries, pending));
  }, emptyTranscript);
  return {
    transcript,
    toggle(id: string, open: boolean) {
      setExpanded((before) => {
        const next = new Set(before);
        if (open) next.add(id);
        else next.delete(id);
        return next;
      });
    },
    reset: () => setExpanded(new Set<string>()),
  };
}

function turnRows(
  turn: Turn,
  work: readonly AgentTranscriptEntry[],
  id: string,
  open: boolean,
  mode: ProgressDisplay,
  pending: Set<string>,
): AgentTranscriptEntry[] {
  const { agents, requests, working } = turn;
  const engaged = agents.filter((agent) => agent.pending !== null);
  for (const agent of engaged) pending.add(agent.entry.id);
  const latest = requests.at(-1)?.actionMessage;
  // The pane-wide keyboard target can belong to a different turn. A working side card names its own request.
  const waiting =
    (latest && requestKind(latest)) ??
    engaged.at(-1)?.pending ??
    (working?.card ? working.pending : null);
  const line: AgentTranscriptEntry = {
    ...workLine(work, { id, live: working !== null }, open),
    kind: "turn-work",
    label: working
      ? "Working"
      : agents.some((agent) => agent.running)
        ? "Background work"
        : "Worked",
    turnWork: { agents: agents.length, pending: waiting, working, folded: mode === "folded" },
  };
  const rows = [line, ...requests, ...engaged.map((agent) => agent.entry)];
  if (open) {
    rows.push(
      ...agents
        .filter((agent) => !agent.pending)
        .sort((a, b) => Number(b.running) - Number(a.running))
        .map((agent) => agent.entry),
    );
    for (const entry of work)
      rows.push(
        mode === "all" ? { ...entry, kind: "turn-steps", id: `turn-steps:${entry.id}` } : entry,
      );
  }
  return rows;
}
