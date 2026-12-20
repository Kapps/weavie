import type { AgentPaneUpdate } from "../bridge";
import { journalEntryId } from "./AgentPaneEntry";

export interface ConversationRows {
  readonly key: string;
  readonly indexes: number[];
  readonly children: Set<ConversationRows>;
  readonly cards: Set<ConversationRows>;
  marker: AgentPaneUpdate | null;
  markerIndex: number;
  parent: ConversationRows | null;
  container: ConversationRows | null;
}

export function conversationKey(message: AgentPaneUpdate): string {
  return message.conversationId ? `${message.providerId}\0${message.conversationId}` : "";
}

/** Membership indexes over the accumulator's single row store. */
export class AgentPaneConversationRows {
  readonly conversations = new Map<string, ConversationRows>();
  readonly placements = new Set<ConversationRows>();
  /** A stream and all revisions of an item share its first position. Answers have their own. */
  readonly positions = new Map<string, number>();
  readonly resolutions = new Map<string, number>();
  readonly runEnds = new Map<string, number>();
  private readonly findingIndexes = new Set<number>();
  private findingRows: readonly AgentPaneUpdate[] | undefined;

  constructor(readonly messages: AgentPaneUpdate[]) {
    this.get("");
  }

  get(key: string): ConversationRows {
    let scope = this.conversations.get(key);
    if (scope === undefined) {
      scope = {
        key,
        indexes: [],
        children: new Set(),
        cards: new Set(),
        marker: null,
        markerIndex: -1,
        parent: null,
        container: null,
      };
      this.conversations.set(key, scope);
    }
    return scope;
  }

  register(index: number): void {
    const message = this.messages[index]!;
    const key = journalEntryId(message);
    if (key !== null) {
      if (!this.positions.has(key)) this.positions.set(key, index);
      if (message.type === "input-resolved" && !this.resolutions.has(key))
        this.resolutions.set(key, index);
    }
    if (message.type === "workflow-run-end" && message.run) this.runEnds.set(message.run.id, index);
    this.indexFinding(index, message);
    const scope = this.get(conversationKey(message));
    scope.indexes.push(index);
    if (message.type !== "subagent-started" && message.type !== "side-conversation-started") return;
    if (scope.marker !== null) return;
    scope.marker = message;
    scope.markerIndex = index;
    scope.parent = this.get(
      message.parentItemId ? `${message.providerId}\0${message.parentItemId}` : "",
    );
    scope.parent.children.add(scope);
    this.place(scope);
  }

  replace(index: number, message: AgentPaneUpdate): void {
    this.messages[index] = message;
    this.indexFinding(index, message);
  }

  private indexFinding(index: number, row: AgentPaneUpdate): void {
    if (
      row.type === "item-completed" &&
      row.blockId &&
      (row.itemType === "findingUpdate" || (row.itemType === "block" && row.category === "finding"))
    ) {
      this.findingIndexes.add(index);
    } else if (!this.findingIndexes.delete(index)) return;
    this.findingRows = undefined;
  }

  // A tool may finish after a later row has already published. Activity follows ledger order.
  get findings(): readonly AgentPaneUpdate[] {
    this.findingRows ??= [...this.findingIndexes]
      .sort((a, b) => a - b)
      .map((index) => this.messages[index]!);
    return this.findingRows;
  }

  /** Called only when membership is announced, including announcements arriving after descendants. */
  private place(scope: ConversationRows): void {
    const parent = scope.parent;
    const container =
      parent?.key === "" || parent?.marker?.type === "side-conversation-started"
        ? parent
        : (parent?.container ?? null);
    if (scope.container !== container) {
      this.placements.add(scope);
      if (scope.container !== null) {
        scope.container.cards.delete(scope);
        this.placements.add(scope.container);
      }
      scope.container = container;
      if (container !== null) {
        container.cards.add(scope);
        this.placements.add(container);
      }
    }
    for (const child of scope.children) this.place(child);
  }

  rows(scope: ConversationRows): AgentPaneUpdate[] {
    return scope.indexes.map((index) => this.messages[index]!);
  }
}
