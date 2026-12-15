import { describe, expect, it, vi } from "vitest";

vi.mock("solid-js", async () => await vi.importActual("solid-js/dist/solid.js"));
vi.mock("../bridge", () => ({ registerSessionFeature: () => () => {} }));

import { createRoot } from "solid-js";
import type { AgentPaneUpdate, ClientSession } from "../bridge";
import { AgentPaneAccumulator } from "./AgentPaneAccumulator";
import { estimateEntrySize } from "./AgentPaneEstimate";
import { type AgentPaneModel, createAgentPaneModel } from "./AgentPaneModel";
import { createTestAgentPaneModel } from "./AgentPaneTestModel";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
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
      () => true,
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

  it("keeps a concept on its retry when the stopped conversation receives later output", () => {
    const marker = (conversationId: string) =>
      row({
        type: "side-conversation-started",
        conversationId,
        reviewConceptId: "concept",
        status: "opening",
      });
    withLiveModel((model, publish) => {
      const state = () => model.conceptWalkthroughs.state("concept");
      publish([
        marker("first"),
        row({ conversationId: "first", type: "turn-completed", status: "cancelled" }),
      ]);
      expect(state()?.failure).toBe("Walkthrough generation stopped");
      publish([marker("retry"), { ...walkthrough, conversationId: "retry" }]);
      publish([row({ type: "side-conversation-closed", conversationId: "first" })]);
      expect(state()).toMatchObject({ conversationId: "retry", blockId: "claims", failure: null });
    }, "all");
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
  const prompt = (turnId: string, fields: Partial<AgentPaneUpdate> = {}) =>
    row({ type: "user-message", turnId, itemId: `u-${turnId}`, text: "why", ...fields });
  const pin = (id: string, turnId = "1", fields: Partial<AgentPaneUpdate> = {}) =>
    row({
      turnId,
      itemId: `tool:${id}`,
      itemType: "block",
      category: "finding",
      summary: id,
      blockId: id,
      ...fields,
    });
  const again = (id: string, turnId: string) =>
    row({
      turnId,
      itemId: `tool:${id}-again-${turnId}`,
      itemType: "findingUpdate",
      blockId: id,
      text: "A lock was there all along.",
    });
  const cards = (model: AgentPaneModel) =>
    model.transcript().entries.filter((entry) => entry.kind === "findings");
  const members = (entry: AgentTranscriptEntry) =>
    entry.findingRows!.map((member) => (member.findingUpdate ?? member.block)!.id);

  it("keeps unattributed evidence out of revision history, citation targets and unread counts", () => {
    const savedFinding = { key: "saved", title: "Possibly discarded" };
    withModel([pin("old"), { ...again("old", "2"), savedFinding }], (model) => {
      const readers = model.readers;
      expect(readers.entries().map((entry) => entry.kind)).toEqual(["pin", "saved", "correction"]);
      expect(readers.events().map((entry) => entry.kind)).toEqual(["pin", "correction"]);
      expect(readers.unread().has(savedFinding.key)).toBe(false);
      const correction = readers.events().at(-1)!;
      expect(readers.latest().get(correction.blockKey)).toBe(correction);
      expect(readers.title(correction)).toBe("old");
      expect(readers.byKey().get(savedFinding.key)).toMatchObject({
        title: savedFinding.title,
        change: null,
        time: null,
      });
    });
  });

  it("reports missing older evidence once history is complete", () => {
    createRoot((dispose) => {
      const model = createTestAgentPaneModel({} as ClientSession);
      model.replace([pin("old")]);
      const event = model.readers.events()[0]!;
      expect(model.readers.savedBody(event)).toBeUndefined();
      model.setHistoryComplete(true);
      expect(model.readers.savedBody(event)).toBeNull();
      dispose();
    });
  });

  it("shows a turn's findings as one card at the place of its first", () => {
    const tool = row({ type: "item-started", itemId: "tool:run", itemType: "tool" });
    withModel([prompt("1"), pin("cause"), tool, pin("scope"), pin("fix")], (model) => {
      const entries = model.transcript().entries;
      expect(entries[1]).toMatchObject({
        kind: "findings",
        id: `findings:${entries[1]!.findingRows![0]!.id}`,
      });
      expect(members(entries[1]!)).toEqual(["cause", "scope", "fix"]);
      expect(entries[1]!.findingRows![0]).toMatchObject({
        kind: "block",
        block: { kind: "finding" },
      });
      expect(cards(model)).toHaveLength(1);
      // The card shows one finding at a time: its first until the reader moves.
      expect(estimateEntrySize(entries[1])).toBe(estimateEntrySize(entries[1]!.findingRows![0]));
      expect([...model.findings().keys()]).toEqual(["cause", "scope", "fix"]);
    });
  });

  it("starts a card at each prompt, but not at a steer or another session's message", () => {
    const steer = row({ type: "user-steer", turnId: "1", itemId: "s1", text: "look at boot too" });
    const peer = prompt("p", { origin: { kind: "session", id: "s2", title: "Other" } });
    withModel(
      [
        prompt("1"),
        pin("a"),
        steer,
        pin("b"),
        pin("c"),
        peer,
        pin("d", "p"),
        prompt("2"),
        pin("e", "2"),
      ],
      (model) => {
        const [first, second] = cards(model);
        expect(members(first!)).toEqual(["a", "b", "c", "d"]);
        expect(first!.findingRows!.map((member) => member.afterSteer ?? false)).toEqual([
          false,
          true,
          false,
          false,
        ]);
        expect(members(second!)).toEqual(["e"]);
      },
    );
  });

  it("splits findings when a question is answered and keeps corrections local to each exchange", () => {
    const request = (id: string, itemType: string) =>
      row({ type: "input-requested", itemId: id, requestId: id, itemType, status: "pending" });
    const resolve = (id: string, status: string) =>
      row({ type: "input-resolved", itemId: id, status });
    withModel(
      [
        prompt("1"),
        pin("first"),
        request("form", "elicitation"),
        request("link", "url"),
        resolve("link", "accepted"),
        request("discarded", "elicitation"),
        resolve("discarded", "cancelled"),
        pin("pending"),
        resolve("form", "accepted"),
        pin("next"),
        again("first", "1"),
        again("next", "1"),
      ],
      (model) => {
        const grouped = cards(model);
        expect(grouped.map(members)).toEqual([
          ["first", "pending"],
          ["next", "first"],
        ]);
        expect(grouped[1]!.findingRows![1]!.findingUpdate?.id).toBe("first");
        expect(grouped[1]!.findingRepins).toEqual(["next"]);
        expect(model.findingNavigation.takeReveal()).toEqual({
          id: grouped[1]!.id,
          automatic: true,
        });
      },
    );
  });

  it("adds a correction of an earlier turn's finding to the later card, and updates its own turn's in place", () => {
    withModel(
      [
        prompt("1"),
        pin("cause"),
        prompt("2"),
        pin("scope", "2"),
        again("cause", "2"),
        again("scope", "2"),
      ],
      (model) => {
        const [first, second] = cards(model);
        expect(members(first!)).toEqual(["cause"]);
        expect(members(second!)).toEqual(["scope", "cause"]);
        expect(second!.findingRows![1]).toMatchObject({
          kind: "finding-updated",
          findingUpdate: { id: "cause" },
          text: "A lock was there all along.",
        });
        expect(second!.findingRepins).toEqual(["scope"]);
        expect(model.findingUpdated(first!.findingRows![0]!)).toBe(true);
        expect(model.findingUpdated(second!.findingRows![0]!)).toBe(true);
      },
    );
    withModel([prompt("1"), pin("cause"), prompt("2"), again("cause", "2"), prompt("3")], (model) =>
      expect(model.findingUpdated(cards(model)[0]!.findingRows![0]!)).toBe(false),
    );
  });

  it("groups a side conversation's findings by its own turns", () => {
    const side = (fields: Partial<AgentPaneUpdate>) =>
      row({ conversationId: "btw", threadId: "btw", ...fields });
    withModel(
      [
        prompt("1"),
        pin("main"),
        side({ type: "side-conversation-started", itemId: "btw", text: "aside" }),
        side({ type: "user-message", turnId: "b1", itemId: "bu1", text: "and this?" }),
        side(pin("x", "b1")),
        side(pin("y", "b1")),
        side({ type: "user-message", turnId: "b2", itemId: "bu2", text: "more" }),
        side(pin("z", "b2")),
      ],
      (model) => {
        expect(cards(model).map(members)).toEqual([["main"]]);
        const nested = model
          .conversation("btw")!
          .asideEntries!.filter((entry) => entry.kind === "findings");
        expect(nested.map(members)).toEqual([["x", "y"], ["z"]]);
      },
    );
  });
});
