import { createStore, reconcile } from "solid-js/store";
import type { AgentPaneUpdate } from "../bridge";
import type { CommandResult } from "../commands/types";
import type { ConversationRows } from "./AgentPaneConversationRows";

interface WalkthroughRequest {
  markerIndex: number;
  conversationId: string;
  blockId: string | null;
  failure: string | null;
}

/** A request follows the side that wrote it, including when its opening marker is replayed from history. */
export function createConceptWalkthroughs() {
  const [requests, setRequests] = createStore<Partial<Record<string, WalkthroughRequest>>>({});
  const [submissions, setSubmissions] = createStore<
    Partial<Record<string, { previous: string | undefined; failure: string | null }>>
  >({});

  return {
    state(id: string) {
      const request = requests[id];
      const submission = submissions[id];
      if (submission && submission.previous === request?.conversationId) {
        return { blockId: null, conversationId: null, failure: submission.failure };
      }
      return request;
    },
    async submit(id: string, send: () => Promise<CommandResult>) {
      const previous = requests[id]?.conversationId;
      setSubmissions(id, { previous, failure: null });
      const outcome = await send();
      if (!outcome.ok)
        setSubmissions(id, { previous, failure: outcome.error || "Walkthrough request failed" });
    },
    project(scope: ConversationRows, rows: readonly AgentPaneUpdate[], active: boolean) {
      const id = scope.marker?.reviewConceptId;
      if (!id || (requests[id]?.markerIndex ?? -1) > scope.markerIndex) return;
      const conversationId = scope.marker!.conversationId!;
      const block = rows.find(
        (row) =>
          row.type === "item-completed" &&
          row.itemType === "block" &&
          row.category === "walkthrough",
      );
      const end = rows.findLast(
        (row) =>
          row.type === "turn-completed" ||
          row.type === "side-conversation-failed" ||
          row.type === "side-conversation-closed",
      );
      let failure = null;
      if (!block && !active && end && end.status !== "authentication_required") {
        failure =
          end.summary ||
          rows.findLast((row) => row.type === "error")?.text ||
          (end.status === "cancelled"
            ? "Walkthrough generation stopped"
            : "The conversation ended without publishing a walkthrough");
      }
      if (submissions[id] && submissions[id]?.previous !== conversationId)
        setSubmissions(id, undefined);
      setRequests(id, {
        markerIndex: scope.markerIndex,
        conversationId,
        blockId: block?.blockId ?? null,
        failure,
      });
    },
    clearHistory() {
      setRequests(reconcile({}));
    },
    clearSubmissions() {
      setSubmissions(reconcile({}));
    },
  };
}
