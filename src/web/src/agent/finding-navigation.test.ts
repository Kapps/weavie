import { describe, expect, it, vi } from "vitest";

vi.mock("solid-js", async () => await vi.importActual("solid-js/dist/solid.js"));
vi.mock("../bridge", () => ({ registerSessionFeature: () => () => {} }));

import { createRoot } from "solid-js";
import type { AgentPaneUpdate, ClientSession } from "../bridge";
import { AgentPaneConversationRows } from "./AgentPaneConversationRows";
import { createAgentPaneModel } from "./AgentPaneModel";
import { shownIndex, unseenFindingRow } from "./finding-navigation";

const row = (fields: Partial<AgentPaneUpdate>): AgentPaneUpdate => ({
  type: "item-completed",
  providerId: "fake",
  threadId: "t",
  turnId: "1",
  ...fields,
});
const prompt = (turnId: string) =>
  row({ type: "user-message", turnId, itemId: `u-${turnId}`, text: "inspect" });
const pin = (id: string, turnId = "1") =>
  row({ turnId, itemId: `tool:${id}`, blockId: id, itemType: "block", category: "finding" });

type Model = ReturnType<typeof createAgentPaneModel>;

// A model loaded from `messages` like history, which the check can extend as live rows arrive.
function withModel(
  messages: AgentPaneUpdate[],
  check: (model: Model, session: ClientSession, arrive: (message: AgentPaneUpdate) => void) => void,
) {
  createRoot((dispose) => {
    const session = {} as ClientSession;
    const model = createAgentPaneModel(
      session,
      () => "all",
      () => "all",
      () => true,
    );
    const rows = new AgentPaneConversationRows(messages);
    for (const index of rows.messages.keys()) rows.register(index);
    model.load(rows);
    check(model, session, (message) => {
      rows.messages.push(message);
      rows.register(rows.messages.length - 1);
      model.publish(rows, [message]);
      model.load(rows);
    });
    dispose();
  });
}

const shownId = (model: Model) => model.findingNavigation.current()?.block?.id;

describe("finding navigation", () => {
  it("steps within the current card, stopping at its first and last finding", () => {
    withModel([prompt("1"), pin("a"), pin("b"), pin("c")], (model) => {
      const nav = model.findingNavigation;
      const card = nav.card()!;
      expect(shownId(model)).toBe("a");
      expect(nav.edge(card.id, -1)).toBe(true);
      expect(nav.takeReveal()).toBeNull();

      expect(nav.step(1)).toBe(true);
      expect(shownId(model)).toBe("b");
      // A step keeps the reader where they are: it asks for no row.
      expect(nav.takeReveal()).toBeNull();
      nav.step(1);
      nav.step(1);
      expect(shownId(model)).toBe("c");
      expect(nav.edge(card.id, 1)).toBe(true);
      nav.step(-1);
      expect(shownId(model)).toBe("b");
      expect([nav.edge(card.id, -1), nav.edge(card.id, 1)]).toEqual([false, false]);
    });
  });

  it("keeps each card's finding, and steps the card last pressed or stepped", () => {
    withModel(
      [prompt("1"), pin("a"), pin("b"), prompt("2"), pin("x", "2"), pin("y", "2")],
      (model) => {
        const nav = model.findingNavigation;
        const [first, second] = nav.cards();
        expect(nav.card()?.id).toBe(second!.id);
        nav.step(1);
        expect(shownId(model)).toBe("y");

        nav.select(first!.findingRows![0]!.id);
        nav.step(1);
        expect(shownId(model)).toBe("b");
        nav.select(second!.id);
        expect(shownId(model)).toBe("y");
      },
    );
  });

  it("marks a finding that arrives while another is shown as new, and never moves off the shown one", () => {
    withModel([prompt("1"), pin("a")], (model, session, arrive) => {
      const nav = model.findingNavigation;
      nav.takeReveal();
      arrive(pin("b"));
      arrive(pin("c"));
      const card = nav.card()!;
      expect(shownId(model)).toBe("a");
      expect(card.findingRows!.map((_, index) => unseenFindingRow(session, card, index))).toEqual([
        false,
        true,
        true,
      ]);
      expect(nav.takeReveal()).toBeNull();

      nav.step(1);
      expect(
        nav.card()!.findingRows!.map((_, index) => unseenFindingRow(session, nav.card()!, index)),
      ).toEqual([false, false, true]);
    });
  });

  it("shows a finding by its row for a mention, in its own card", () => {
    withModel([prompt("1"), pin("a"), pin("b"), prompt("2"), pin("x", "2")], (model, session) => {
      const nav = model.findingNavigation;
      const [first] = nav.cards();
      expect(nav.show(first!.findingRows![1]!.id)).toBe(true);
      expect(nav.card()?.id).toBe(first!.id);
      expect(shownIndex(session, first!)).toBe(1);
      expect(nav.takeReveal()).toEqual({ id: first!.id, automatic: false });
      expect(nav.show("nothing")).toBe(false);
    });
  });

  it("selects the first card after the latest prompt, and releases everything on reset", () => {
    withModel([prompt("1"), pin("a"), prompt("2")], (model, _session, arrive) => {
      const nav = model.findingNavigation;
      arrive(pin("x", "2"));
      expect(nav.card()!.findingRows![0]!.block?.id).toBe("x");

      model.reset();
      expect(nav.current()).toBeUndefined();
      expect(nav.step(-1)).toBe(false);
      expect(nav.takeReveal()).toBeNull();
    });
  });
});
