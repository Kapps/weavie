import { createRoot } from "solid-js";
import {
  type AgentBlockRecord,
  type AgentPaneUpdate,
  type AgentPaneWireUpdate,
  type ClientSession,
  sessionResourceUrl,
} from "../bridge";
import { sessionInfo } from "../chrome/session-store";
import { keyHintInCatalog } from "../commands/key-hint";
import { registerCommand } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { readJsonStream } from "../messaging/json-stream";
import {
  createSessionOwnedResource,
  createSessionOwnedState,
} from "../messaging/session-owned-state";
import { clearNotification, notify } from "../notify/notify";
import {
  agentInputRequestKey,
  clearAgentInputDraft,
  clearAgentInputDrafts,
} from "./AgentInputDrafts";
import { AgentPaneAccumulator } from "./AgentPaneAccumulator";
import type { AgentPaneConversationRows } from "./AgentPaneConversationRows";
import { type AgentPaneModel, createAgentPaneModel } from "./AgentPaneModel";
import { forgetCardPresses, noteCardRecorded } from "./agent-cards";
import { agentDisplay } from "./agent-display";
import { clearBlocks, putBlocks } from "./block-store";
import { clearReplyComposers, setComposerDraft } from "./composer-store";

export type { AgentPaneModel, AgentSectionLabel } from "./AgentPaneModel";

const models = createSessionOwnedResource(
  (session) =>
    createRoot((dispose) => ({
      ...createAgentPaneModel(
        session,
        () => agentDisplay().thoughtDisplay,
        () => agentDisplay().progressDisplay,
      ),
      dispose,
    })),
  (_session, model) => model.dispose(),
);
const authenticationTerminals = createSessionOwnedState(() => false);

const histories = createSessionOwnedResource(createHistory, (_session, history) =>
  history.dispose(),
);

function createHistory(session: ClientSession) {
  const errorKey = `agent-history:${session.connection.id}:${session.address.incarnation}`;
  const accumulator = new AgentPaneAccumulator(
    (callback) => requestAnimationFrame(callback),
    // Deferred: the accumulator raises this while it is still writing the record that changed the generation,
    // and resyncing mutates that same slot. `resyncPane` is hoisted; it only runs once setup has finished.
    () => queueMicrotask(resyncPane),
  );
  const feature = session.feature("agent");
  let historyAbort: AbortController | null = null;
  let historyGeneration: number | null = null;
  let historyRevision: number | null = null;

  interface HistorySnapshot {
    generation: number;
    revision: number;
    count: number;
    complete: boolean;
    messages: AgentPaneWireUpdate[];
    blocks: AgentBlockRecord[];
  }

  const startHistory = (): void => {
    if (historyAbort !== null || model.historyComplete()) {
      return;
    }
    const abort = new AbortController();
    historyAbort = abort;
    clearAgentInputDrafts(session);
    void loadHistory(abort)
      .catch((error: unknown) => {
        if (!abort.signal.aborted) {
          notify(
            "error",
            `History for ${sessionInfo(session)?.label ?? session.address.slot} is incomplete: ${String(error)}. Use Reload Agent History${keyHintInCatalog(session.connection.id, CommandIds.reloadAgentHistory)} to retry.`,
            errorKey,
          );
        }
      })
      .finally(() => {
        if (historyAbort === abort) {
          historyAbort = null;
        }
      });
  };

  const model = models.get(session)!;

  const offHello = session.connection.onHello(() => {
    model.setHistoryComplete(false);
    historyAbort?.abort();
    historyAbort = null;
    accumulator.abandonHistory("pane");
    startHistory();
  });

  async function loadHistory(abort: AbortController): Promise<void> {
    const url = sessionResourceUrl(session, "/weavie-agent-history");
    if (historyGeneration !== null && historyRevision !== null) {
      url.searchParams.set("knownGeneration", historyGeneration.toString());
      url.searchParams.set("knownRevision", historyRevision.toString());
    }
    const response = await fetch(url, { signal: abort.signal });
    let received = 0;
    let baseline: HistorySnapshot | null = null;
    for await (const batch of readJsonStream<HistorySnapshot>(response)) {
      abort.signal.throwIfAborted();
      const firstBatch = baseline === null;
      if (
        baseline !== null &&
        (batch.generation !== baseline.generation ||
          batch.revision !== baseline.revision ||
          batch.count !== baseline.count)
      ) {
        throw new Error("History response changed its snapshot.");
      }
      baseline = batch;
      received += batch.messages.length;
      if (received > batch.count || (batch.complete && received !== batch.count)) {
        throw new Error("History response has an incorrect record count.");
      }
      accumulator.mergeHistory("pane", batch.generation, batch.messages, batch.complete, load);
      if (batch.complete) {
        putBlocks(session, batch.blocks);
        historyGeneration = batch.generation;
        historyRevision = batch.revision;
        model.setHistoryComplete(true);
        clearNotification(errorKey);
        return;
      }
      if (firstBatch) {
        await new Promise<void>((resolve) => requestAnimationFrame(() => resolve()));
      }
    }
    throw new Error("History response ended before completion.");
  }

  let appliedDrafts = 0;
  const applyMessageState = (message: AgentPaneUpdate): void => {
    if (message.type === "input-resolved") {
      clearAgentInputDraft(session, agentInputRequestKey(message));
    }
  };
  const applyNewDrafts = (messages: readonly AgentPaneUpdate[]): void => {
    let occurrence = 0;
    for (const message of messages) {
      if (message.type !== "draft") {
        continue;
      }
      occurrence += 1;
      if (occurrence > appliedDrafts) {
        setComposerDraft(session, message.text ?? "");
      }
    }
    appliedDrafts = Math.max(appliedDrafts, occurrence);
  };
  const publish = (rows: AgentPaneConversationRows, changes: AgentPaneUpdate[]): void => {
    if (changes.length === 0) applyNewDrafts(rows.messages);
    else
      for (const message of changes) {
        if (message.type === "draft") {
          setComposerDraft(session, message.text ?? "");
          appliedDrafts += 1;
        }
      }
    model.publish(rows, changes);
    // After the model, so a press gives way only once the card reads what the host recorded.
    if (changes.length === 0) forgetCardPresses(session);
    else for (const message of changes) noteCardRecorded(session, message);
  };
  const load = (rows: AgentPaneConversationRows): void => {
    applyNewDrafts(rows.messages);
    model.load(rows);
  };
  const ingest = (message: AgentPaneUpdate): void => {
    model.noteLive();
    applyMessageState(message);
    accumulator.ingest("pane", message, publish);
  };
  const offPane = feature.on<AgentPaneWireUpdate>("pane", ingest);
  const offBlock = feature.on<AgentBlockRecord>("block", (record) => putBlocks(session, [record]));
  const offAuthenticationTerminal = feature.on<{ active: boolean }>(
    "authenticationTerminal",
    ({ active }) => {
      authenticationTerminals.update(session, () => active);
    },
  );
  const offBatch = feature.on<{ messages: AgentPaneWireUpdate[] }>("paneBatch", ({ messages }) => {
    model.noteLive();
    for (const message of messages) {
      applyMessageState(message);
    }
    accumulator.ingestBatch("pane", messages, publish);
  });
  // Re-fetch the transcript from the host, discarding every ordinal this client holds. Reached two ways: the
  // host announcing a reset, and a live record arriving from a newer generation, which says the same thing.
  function resyncPane(): void {
    historyAbort?.abort();
    historyAbort = null;
    model.setHistoryComplete(false);
    historyGeneration = null;
    historyRevision = null;
    appliedDrafts = 0;
    clearBlocks(session);
    clearReplyComposers(session);
    forgetCardPresses(session);
    accumulator.reset("pane", () => model.reset());
    startHistory();
  }

  const offReset = feature.on("paneReset", resyncPane);
  startHistory();
  return {
    reload: () => {
      historyAbort?.abort();
      historyAbort = null;
      model.setHistoryComplete(false);
      accumulator.abandonHistory("pane");
      startHistory();
    },
    dispose: () => {
      historyAbort?.abort();
      clearNotification(errorKey);
      offPane();
      offBlock();
      offAuthenticationTerminal();
      offBatch();
      offReset();
      offHello();
    },
  };
}

registerCommand(CommandIds.reloadAgentHistory, (_args, { session }) => {
  if (session === null) return false;
  histories.get(session)?.reload();
});

/** Fetches the complete record behind a history row whose tool output was deferred. */
export function loadToolOutput(
  session: ClientSession,
  message: AgentPaneWireUpdate,
): Promise<AgentPaneWireUpdate> {
  return session
    .feature("agent")
    .request<AgentPaneWireUpdate, { generation: number; ordinal: number }>("toolOutput", {
      generation: message.generation,
      ordinal: message.ordinal,
    });
}

export function agentPaneModel(session: ClientSession | null): AgentPaneModel | null {
  return models.get(session) ?? null;
}

export function agentAuthenticationTerminalActive(session: ClientSession | null): boolean {
  return authenticationTerminals.get(session) === true;
}
