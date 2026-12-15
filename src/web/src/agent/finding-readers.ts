import { type Accessor, batch, createMemo, createSignal } from "solid-js";
import type { AgentBlock, AgentPaneUpdate, ClientSession } from "../bridge";
import { blockKey, paneItemIdentity } from "./AgentPaneIdentity";
import { agentBlock } from "./block-store";

export interface FindingEvent {
  key: string;
  id: string;
  conversationId: string | null;
  title: string | null;
  change: string | null;
  time: number | null;
  revision: string | null;
  blockKey: string;
}

export const isFindingEvent = (row: AgentPaneUpdate): boolean =>
  row.type === "item-completed" &&
  !!row.blockId &&
  (row.itemType === "findingUpdate" || (row.itemType === "block" && row.category === "finding"));

export function createFindingReaders(session: ClientSession, historyComplete: Accessor<boolean>) {
  const [events, setEvents] = createSignal<readonly FindingEvent[]>([]);
  const [peek, setPeek] = createSignal<{ key: string; anchor: HTMLElement } | null>(null);
  const [selection, setSelection] = createSignal<{ key: string } | null>(null);
  const [query, setQuery] = createSignal("");
  const [reveal, setReveal] = createSignal<{ key: string } | null>(null);
  const activity = { query, setQuery, reveal, setReveal, position: { first: "", top: 0 } };
  let activityBody: { key: string; block: AgentBlock } | undefined;
  const [unread, setUnread] = createSignal<ReadonlySet<string>>(new Set());
  const byKey = createMemo(() => new Map(events().map((event) => [event.key, event])));
  const latest = createMemo(() => new Map(events().map((event) => [event.blockKey, event])));
  const [contextRow, setContextRow] = createSignal<{ conversationId: string; card: string } | null>(
    null,
  );
  const read = (key: string) =>
    setUnread((previous) => {
      if (!previous.has(key)) return previous;
      const next = new Set(previous);
      next.delete(key);
      return next;
    });
  const closePeek = () => setPeek(null);
  return {
    activity,
    contextRow,
    setContextRow,
    events,
    byKey,
    latest,
    peek,
    closePeek,
    selection,
    unread,
    publish(rows: readonly AgentPaneUpdate[], live: boolean) {
      const original = new Set<string>();
      const next: FindingEvent[] = [];
      for (const row of rows) {
        if (!isFindingEvent(row)) continue;
        const id = row.blockId!;
        const key = row.findingRevision ?? paneItemIdentity(row);
        if (!key) continue;
        const scope = blockKey(row.providerId, row.conversationId, id);
        if (row.itemType === "findingUpdate" && !original.has(scope)) continue;
        const event = {
          id,
          key,
          blockKey: scope,
          conversationId: row.conversationId ?? null,
          title: row.summary ?? null,
          change: row.itemType === "findingUpdate" ? (row.text ?? "") : null,
          time: row.completedAtMs ?? null,
          revision: row.findingRevision ?? null,
        };
        if (row.itemType === "block") original.add(scope);
        const existing = byKey().get(key);
        next.push(
          existing && existing.title === event.title && existing.change === event.change
            ? existing
            : event,
        );
      }
      const previous = byKey();
      batch(() => {
        setEvents(next);
        setUnread(
          (old) =>
            new Set(
              next
                .filter((event) => old.has(event.key) || (live && !previous.has(event.key)))
                .map((event) => event.key),
            ),
        );
        const open = peek();
        if (open && !byKey().has(open.key)) closePeek();
        if (selection() && !byKey().has(selection()!.key)) {
          setSelection(null);
          setReveal(null);
          activityBody = undefined;
        }
      });
    },
    showPeek(key: string, anchor: HTMLElement) {
      batch(() => {
        read(key);
        setPeek({ key, anchor });
      });
    },
    select(key: string) {
      batch(() => {
        read(key);
        setSelection({ key });
        setReveal({ key });
      });
    },
    title(event: FindingEvent) {
      return (
        event.title ??
        (latest().get(event.blockKey)?.key === event.key
          ? agentBlock(session, event.blockKey)?.block.title
          : null) ??
        event.id
      );
    },
    rememberActivityBody(key: string, block: AgentBlock) {
      if (selection()?.key === key) activityBody = { key, block };
    },
    savedBody(event: FindingEvent): AgentBlock | null | undefined {
      if (activityBody?.key === event.key) return activityBody.block;
      const current = agentBlock(session, event.blockKey)?.block;
      if (event.revision) return current?.findingRevision === event.revision ? current : undefined;
      if (
        latest().get(event.blockKey)?.key !== event.key ||
        current?.evidenceUnavailable ||
        current?.findingRevision
      )
        return null;
      return current ?? (historyComplete() ? null : undefined);
    },
    revision(event: FindingEvent): Promise<AgentBlock> {
      return session.feature("agent").request<AgentBlock, unknown>("findingRevision", {
        conversationId: event.conversationId,
        blockId: event.id,
        revision: event.revision,
      });
    },
  };
}
export type FindingReaders = ReturnType<typeof createFindingReaders>;
