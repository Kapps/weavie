import { expect } from "@playwright/test";
import { type AgentPane, agentTurns, test, wheelUp } from "./harness/agent-pane";
import { frames } from "./harness/render-budget";

const turn = { providerId: "acp", turnId: "live" };

function pin(pane: AgentPane, id: string): void {
  pane.host.publishSession(pane.session.address, "agent", "block", {
    providerId: "acp",
    generation: 1,
    revision: 1,
    block: { id, title: id, finding: {} },
  });
  pane.host.publishAgentPane(pane.session.address, {
    ...turn,
    type: "item-completed",
    itemId: id,
    itemType: "block",
    category: "finding",
    blockId: id,
  });
}

function longReply(pane: AgentPane, itemId: string): void {
  pane.host.publishAgentPane(pane.session.address, {
    ...turn,
    type: "agent-message-delta",
    itemType: "agentMessage",
    itemId,
    text: Array.from({ length: 80 }, (_, n) => `Paragraph ${n} in ${itemId}.`).join("\n\n"),
  });
}

test("a long reply yields to the first finding and the finding yields to an approval", async ({
  page,
  openPanes,
}) => {
  const pane = await openPanes({ findings: agentTurns(30) });
  await expect(pane.body.getByText("Answer 29", { exact: true })).toBeInViewport();
  const draft = page.locator("[data-agent-composer] textarea");
  await draft.fill("keep typing here");
  longReply(pane, "before");
  await expect(page.getByRole("button", { name: "Jump to latest" })).toBeVisible();
  const card = pane.body.locator('.agent-finding[aria-current="true"]');
  pin(pane, "first");
  await expect(card).toBeInViewport();
  longReply(pane, "after");
  await frames(page, 3);
  await expect(card).toBeInViewport();
  pane.host.publishAgentPane(pane.session.address, {
    ...turn,
    type: "approval-requested",
    itemId: "approval",
    requestId: "approval",
    status: "pending",
    summary: "Run the tests",
  });
  await expect(pane.body.locator(".agent-entry-request")).toBeInViewport();
  await expect(draft).toBeFocused();
  await expect(draft).toHaveValue("keep typing here");
});

test("a finding stays visible as a fresh transcript grows and a steer starts a new selection", async ({
  page,
  openPanes,
}) => {
  const pane = await openPanes({ fresh: [] });
  await expect(page.locator("[data-agent-composer] textarea")).toBeVisible();
  const publish = (type: string, text: string) =>
    pane.host.publishAgentPane(pane.session.address, { ...turn, type, text, itemId: text });
  publish("user-message", "inspect");
  pin(pane, "first");
  const selected = pane.body.locator('.agent-finding[aria-current="true"] .agent-finding-id');
  await expect(selected).toHaveText("first");
  await expect(selected).toBeInViewport();
  for (let n = 0; n < 18; n++) {
    pin(pane, `later-${n}`);
    await frames(page, 1);
  }
  await expect(selected).toHaveText("first");
  await expect(selected).toBeInViewport();

  publish("user-steer", "look again");
  pin(pane, "after-steer");
  await expect(selected).toHaveText("after-steer");
  await expect(selected).toBeInViewport();

  await wheelUp(pane, 1000, 200);
  publish("user-steer", "inspect further");
  pin(pane, "reading-elsewhere");
  const latest = page.getByRole("button", { name: "Jump to latest" });
  await expect(latest).toContainText("New output");
  await expect(selected).not.toBeInViewport();
  await latest.click();
  await expect(selected).toHaveText("reading-elsewhere");
  await expect(selected).toBeInViewport();
});
