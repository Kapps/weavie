import { describe, expect, it } from "vitest";
import type { AgentPaneUpdate } from "../bridge";
import type { CollapsibleCard } from "./agent-cards";
import { createCardPresses } from "./card-presses";

const cards: [CollapsibleCard, AgentPaneUpdate][] = [
  [
    { kind: "aside", conversationId: "side" },
    { type: "side-conversation-collapsed", providerId: "acp", conversationId: "side" },
  ],
  [
    { kind: "dashboard", conversationId: null, dashboardId: "rollout" },
    { type: "dashboard-collapsed", providerId: "acp", itemId: "dashboard:rollout" },
  ],
  [
    { kind: "dashboard", conversationId: "side", dashboardId: "rollout" },
    {
      type: "dashboard-collapsed",
      providerId: "acp",
      conversationId: "side",
      itemId: "dashboard:rollout",
    },
  ],
  [
    { kind: "walkthrough", conversationId: null, blockId: "claims" },
    { type: "block-collapsed", providerId: "acp", blockId: "claims" },
  ],
];

describe("card presses", () => {
  it.each(cards)("holds a press on %o until the host records every press", (card, echo) => {
    const presses = createCardPresses();
    presses.press(card, true);
    presses.press(card, false);
    presses.recorded(echo);
    expect(presses.collapsed(card)).toBe(false);
    presses.recorded(echo);
    expect(presses.collapsed(card)).toBeUndefined();
  });

  it("keeps a later press when an earlier one is refused", () => {
    const presses = createCardPresses();
    const [card] = cards[0]!;
    const refused = presses.press(card, true);
    presses.press(card, false);
    refused();
    expect(presses.collapsed(card)).toBe(false);
  });

  it("ignores another card's echo, takes back a refused press, and forgets every press on a full read", () => {
    const presses = createCardPresses();
    const [aside, asideEcho] = cards[0]!;
    const [dashboard] = cards[1]!;
    presses.press(aside, true);
    presses.recorded({ ...asideEcho, conversationId: "other" });
    expect(presses.collapsed(aside)).toBe(true);
    presses.press(dashboard, true)();
    expect(presses.collapsed(dashboard)).toBeUndefined();
    presses.forget();
    expect(presses.collapsed(aside)).toBeUndefined();
  });
});
