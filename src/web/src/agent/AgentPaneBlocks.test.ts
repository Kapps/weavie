import { describe, expect, it, vi } from "vitest";

vi.mock("solid-js", async () => await vi.importActual("solid-js/dist/solid.js"));
vi.mock("../bridge", () => ({ registerSessionFeature: () => () => {} }));

import { createRoot } from "solid-js";
import type { AgentPaneUpdate, ClientSession } from "../bridge";
import { AgentPaneAccumulator } from "./AgentPaneAccumulator";
import { AgentPaneConversationRows } from "./AgentPaneConversationRows";
import { estimateEntrySize } from "./AgentPaneEstimate";
import { type AgentPaneModel, createAgentPaneModel } from "./AgentPaneModel";
import type { AgentBlockTranscriptEntry } from "./AgentPaneTranscriptTypes";
import type { ProgressDisplay } from "./AgentUpdatePresentation";
import { chartHeight } from "./agent-block-layout";

const row = (fields: Partial<AgentPaneUpdate>): AgentPaneUpdate => ({
  type: "item-completed",
  providerId: "fake",
  threadId: "t",
  turnId: "1",
  ...fields,
});
const marker = row({
  itemId: "dashboard:rollout",
  itemType: "dashboard",
  summary: "Checkout rollout",
});
const member = (id: string, turnId: string, text?: string): AgentPaneUpdate =>
  row({
    turnId,
    itemId: `tool:${id}`,
    itemType: "block",
    category: "chart",
    summary: `${id} chart`,
    blockId: id,
    parentItemId: "dashboard:rollout",
    ...(text === undefined ? {} : { text }),
  });

const withModel = (
  messages: readonly AgentPaneUpdate[],
  check: (model: AgentPaneModel) => void,
  progress: ProgressDisplay = "all",
) => withBatches([messages], check, progress);

function withBatches(
  batches: readonly (readonly AgentPaneUpdate[])[],
  check: (model: AgentPaneModel) => void,
  progress: ProgressDisplay = "all",
) {
  withLiveModel((model, publish) => {
    for (const messages of batches) publish(messages);
    check(model);
  }, progress);
}

// A model the check feeds batches of rows as the host would send them.
function withLiveModel(
  check: (model: AgentPaneModel, publish: (messages: readonly AgentPaneUpdate[]) => void) => void,
  progress: ProgressDisplay,
) {
  createRoot((dispose) => {
    const model = createAgentPaneModel(
      {} as ClientSession,
      () => "all",
      () => progress,
    );
    let flush = () => {};
    const accumulator = new AgentPaneAccumulator((callback) => {
      flush = callback;
    });
    check(model, (messages) => {
      accumulator.ingestBatch("test", messages, model.publish);
      flush();
    });
    dispose();
  });
}

describe("a card's press", () => {
  const cards = [
    {
      card: { kind: "walkthrough", conversationId: null, blockId: "claims" },
      row: row({ itemId: "tool:w", itemType: "block", category: "walkthrough", blockId: "claims" }),
      recorded: { type: "block-collapsed", itemId: "tool:w", blockId: "claims" },
    },
    {
      card: { kind: "dashboard", conversationId: null, dashboardId: "rollout" },
      row: marker,
      recorded: { ...marker, type: "dashboard-collapsed" },
    },
  ] as const;

  it.each(cards)("shows on a $card.kind at once and stays once the host records it", (card) => {
    withLiveModel((model, publish) => {
      const collapsed = () => model.collapsed(model.transcript().entries[0]!);
      publish([card.row]);
      for (const press of [true, false]) {
        model.pressCard(card.card, press);
        expect(collapsed()).toBe(press);
        publish([row({ ...card.recorded, status: press ? "collapsed" : "expanded" })]);
        expect(collapsed()).toBe(press);
      }
    }, "all");
  });

  it.each(cards)("gives way on a $card.kind to what the host recorded when refused", (card) => {
    withLiveModel((model, publish) => {
      publish([card.row]);
      model.pressCard(card.card, true);
      const refused = model.pressCard(card.card, false);
      publish([row({ ...card.recorded, status: "collapsed" })]);
      refused();
      expect(model.collapsed(model.transcript().entries[0]!)).toBe(true);
    }, "all");
  });
});

describe("dashboards", () => {
  it("gathers every block that names a dashboard into its card, and lines a later turn's block", () => {
    withModel(
      [
        row({ type: "user-message", itemId: "u1", text: "watch it" }),
        member("p95", "1"),
        marker,
        member("err", "1"),
        row({ type: "user-message", turnId: "2", itemId: "u2", text: "add rps" }),
        member("rps", "2", "added to Checkout rollout"),
      ],
      (model) => {
        const entries = model.transcript().entries;
        expect(entries.map((entry) => entry.kind)).toEqual([
          "message",
          "dashboard",
          "message",
          "block-added",
        ]);
        const card = entries[1]!;
        expect(card).toMatchObject({ summary: "Checkout rollout", dashboardId: "rollout" });
        expect(card.asideEntries!.map((block) => block.block!.id)).toEqual(["p95", "err", "rps"]);
        expect(card.asideEntries!.map((block) => block.dashboardId)).toEqual([
          "rollout",
          "rollout",
          "rollout",
        ]);
        expect(entries[3]).toMatchObject({
          summary: "rps chart · added to Checkout rollout",
          dashboardId: "rollout",
        });
        expect(model.transcript().cardIndexes).toEqual([1]);
        expect(model.dashboard(null, "rollout")).toBe(card);
        expect(model.block(null, "rps")).toBe(card.asideEntries![2]);
        expect(model.cards()).toEqual([card]);
        expect(estimateEntrySize(card)).toBe(76 + 3 * chartHeight);
      },
    );
  });

  it("collapses a card off the strip, and shows only a later block's line before its dashboard row loads", () => {
    withModel(
      [
        member("p95", "1"),
        marker,
        { ...marker, type: "dashboard-collapsed", summary: null, status: "collapsed" },
      ],
      (model) => {
        const card = model.dashboard(null, "rollout")!;
        expect(card.asideCollapsed).toBe(true);
        expect(model.cards()).toEqual([]);
        expect(estimateEntrySize(card)).toBe(76);
      },
    );
    withModel([member("rps", "2", "added to Checkout rollout")], (model) => {
      expect(model.transcript().entries.map((entry) => entry.kind)).toEqual(["block-added"]);
      expect(model.block(null, "rps")).toBeUndefined();
    });
  });

  it("drops a retracted dashboard with its blocks", () => {
    withModel(
      [
        member("p95", "1"),
        marker,
        row({ type: "item-retracted", itemId: "tool:p95" }),
        row({ type: "item-retracted", itemId: "dashboard:rollout" }),
      ],
      (model) => {
        expect(model.transcript().entries).toEqual([]);
        expect(model.dashboard(null, "rollout")).toBeUndefined();
      },
    );
  });

  it("lists a card the strip can read once earlier replies are folded ahead of it", () => {
    const reply = (n: number) =>
      row({ itemId: `a${n}`, itemType: "agentMessage", text: `reply ${n}` });
    withModel(
      [
        row({ type: "user-message", itemId: "u1", text: "go" }),
        reply(1),
        reply(2),
        reply(3),
        reply(4),
        row({ type: "user-message", turnId: "2", itemId: "u2", text: "watch it" }),
        member("p95", "2"),
        { ...marker, turnId: "2" },
      ],
      (model) => {
        expect(model.transcript().entries.map((entry) => entry.kind)).toContain("updates");
        expect(model.cards().map((card) => card.dashboardId)).toEqual(["rollout"]);
      },
      "folded",
    );
  });
});

describe("walkthroughs", () => {
  const walkthrough = row({
    itemId: "tool:w",
    itemType: "block",
    category: "walkthrough",
    summary: "How claims work",
    blockId: "claims",
  });

  it("is a card of its own that collapses by its block", () => {
    withModel(
      [
        walkthrough,
        row({ type: "block-collapsed", itemId: "tool:w", blockId: "claims", status: "collapsed" }),
      ],
      (model) => {
        const card = model.transcript().entries[0]!;
        expect(card).toMatchObject({
          kind: "walkthrough",
          summary: "How claims work",
          block: { id: "claims", kind: "walkthrough" },
          asideCollapsed: true,
        });
        expect(model.transcript().cardIndexes).toEqual([0]);
        expect(model.block(null, "claims")).toBe(card);
      },
    );
  });

  it("keeps a question asked from it out of the transcript and lists it for the walkthrough", () => {
    withModel(
      [
        walkthrough,
        row({
          type: "side-conversation-started",
          conversationId: "q1",
          status: "forking",
          text: "Why a ticket?",
          anchor: {
            conversationId: null,
            blockId: "claims",
            place: "stage/code/0/4",
            quote: "random",
            card: "ask",
          },
        }),
        row({ type: "agent-message-delta", conversationId: "q1", itemId: "a", text: "Because…" }),
      ],
      (model) => {
        expect(model.transcript().entries.map((entry) => entry.kind)).toEqual(["walkthrough"]);
        expect(model.cards().map((card) => card.kind)).toEqual(["walkthrough"]);
        const [question] = model.questions();
        expect(question!.anchor).toMatchObject({ blockId: "claims", place: "stage/code/0/4" });
        expect(question!.entry.summary).toBe("Why a ticket?");
        expect(model.conversation("q1")).toBe(question!.entry);
      },
    );
  });
});

describe("findings", () => {
  it("shows a finding where it was pinned", () => {
    const pin = row({
      itemId: "tool:a",
      itemType: "block",
      category: "finding",
      summary: "It races.",
      blockId: "cause",
    });
    withModel([row({ type: "user-message", itemId: "u1", text: "why" }), pin], (model) => {
      expect(model.transcript().entries[1]).toMatchObject({
        kind: "block",
        summary: "It races.",
        block: { id: "cause", kind: "finding" },
      });
    });
  });

  it("preserves a reading position through later pins and history loads, and releases it on reset", () => {
    createRoot((dispose) => {
      const model = createAgentPaneModel(
        {} as ClientSession,
        () => "all",
        () => "all",
      );
      const prompt = row({ type: "user-message", itemId: "u1", text: "inspect" });
      const pin = (id: string) =>
        row({ itemId: id, blockId: id, itemType: "block", category: "finding" });
      const rows = new AgentPaneConversationRows([prompt, pin("one"), pin("two")]);
      for (const index of rows.messages.keys()) rows.register(index);
      model.load(rows);
      const nav = model.findingNavigation;
      expect(nav.current()?.block?.id).toBe("one");
      expect(nav.takeReveal()).toBeNull();
      nav.step(1);
      expect(nav.takeReveal()?.id).toBe(nav.current()?.id);

      const third = pin("three");
      rows.messages.push(third);
      rows.register(rows.messages.length - 1);
      model.publish(rows, [third]);
      model.load(rows);
      expect(nav.current()?.block?.id).toBe("two");
      expect(nav.takeReveal()).toBeNull();

      model.reset();
      expect(nav.current()).toBeUndefined();
      expect(nav.step(-1)).toBe(false);
      expect(nav.takeReveal()).toBeNull();
      dispose();
    });
  });

  it("leaves a row where a finding was pinned again, and marks the finding until the next prompt", () => {
    const pin = row({
      turnId: "t1",
      itemId: "tool:a",
      itemType: "block",
      category: "finding",
      summary: "It races.",
      blockId: "cause",
    });
    const again = row({
      turnId: "t2",
      itemId: "tool:b",
      itemType: "findingUpdate",
      blockId: "cause",
      text: "A lock was there all along.",
    });
    const tool = row({ type: "item-started", turnId: "t2", itemId: "tool:run", itemType: "tool" });
    const card = (model: AgentPaneModel) =>
      model.transcript().entries[0] as AgentBlockTranscriptEntry;
    // Live, after a step of the turn's work: the row is its own entry, never one more step.
    withBatches([[pin, tool], [again]], (model) => {
      expect(model.transcript().entries.at(-1)).toMatchObject({
        kind: "finding-updated",
        findingUpdate: { id: "cause", key: card(model).block.key },
        text: "A lock was there all along.",
      });
      expect([...model.findings().keys()]).toEqual(["cause"]);
      expect(model.findingUpdated(card(model))).toBe(true);
    });
    // A turn another session's message starts leaves the mark; the user's next prompt clears it.
    const woke = row({
      type: "user-message",
      turnId: "t3",
      itemId: "p3",
      text: "ping",
      origin: { kind: "session", id: "s2", title: "Other" },
    });
    const next = row({ type: "user-message", turnId: "t4", itemId: "u4", text: "and now?" });
    withBatches([[pin, again, woke]], (model) =>
      expect(model.findingUpdated(card(model))).toBe(true),
    );
    withBatches([[pin, again, woke, next]], (model) =>
      expect(model.findingUpdated(card(model))).toBe(false),
    );
  });
});
