import { expect } from "@playwright/test";
import { type AgentPane, agentTurns, test, untilStill, wheelUp } from "./harness/agent-pane";
import { frames } from "./harness/render-budget";

const turn = { providerId: "acp", turnId: "live" };

function pin(pane: AgentPane, id: string, finding: object): void {
  pane.host.publishSession(pane.session.address, "agent", "block", {
    providerId: "acp",
    generation: 1,
    revision: 1,
    block: { id, title: id, finding },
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
  pin(pane, "first", {});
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

test("scrolling back from a pinned finding preserves the unread output indicator", async ({
  page,
  openPanes,
}) => {
  const pane = await openPanes({ unread: agentTurns(30) });
  await expect(pane.body.getByText("Answer 29", { exact: true })).toBeInViewport();
  pin(pane, "first", {});
  await expect(pane.body.locator('.agent-finding[aria-current="true"]')).toBeInViewport();
  longReply(pane, "unread");
  const latest = page.getByRole("button", { name: "Jump to latest" });
  const end = pane.body.getByText("Paragraph 79 in unread.", { exact: true });
  await expect(latest).toContainText("New output");
  await expect(end).not.toBeInViewport();

  const pinnedOffset = await pane.body.evaluate((element) => -element.scrollTop);
  await wheelUp(pane, 360, pinnedOffset);
  await expect(end).not.toBeInViewport();
  await expect(latest).toContainText("New output");

  await latest.click();
  await expect(end).toBeInViewport();
  await expect(latest).toHaveCount(0);
});

test("findings arriving while one is read move nothing, and a steer marks the next one in the same card", async ({
  page,
  openPanes,
}) => {
  const pane = await openPanes({ fresh: [] });
  await expect(page.locator("[data-agent-composer] textarea")).toBeVisible();
  const publish = (type: string, text: string) =>
    pane.host.publishAgentPane(pane.session.address, { ...turn, type, text, itemId: text });
  publish("user-message", "inspect");
  pin(pane, "first", { detail: "The first finding's evidence." });
  const card = pane.body.locator(".agent-finding");
  const shown = card.locator(".agent-finding-id");
  await expect(shown).toHaveText("first");
  await expect(card).toBeInViewport();
  await frames(page, 2);
  const box = await card.boundingBox();
  const offset = await pane.body.evaluate((element) => element.scrollTop);

  for (let n = 0; n < 8; n++) {
    pin(pane, `later-${n}`, {});
    await frames(page, 1);
  }
  publish("user-steer", "look again");
  pin(pane, "after-steer", {});
  await expect(card.locator(".agent-finding-dot")).toHaveCount(10);
  await frames(page, 2);
  await expect(card).toHaveCount(1);
  await expect(shown).toHaveText("first");
  expect(await card.boundingBox()).toEqual(box);
  expect(await pane.body.evaluate((element) => element.scrollTop)).toBe(offset);
  await expect(card.locator(".agent-finding-dot.steer")).toHaveCount(1);
  await expect(card.locator(".agent-finding-dot").nth(9)).toHaveClass(/steer/);
  await expect(card.locator(".agent-finding-dot.unseen")).toHaveCount(9);
});

test("showing a taller finding keeps the card's top where the reader sees it", async ({
  page,
  openPanes,
}) => {
  const pane = await openPanes({ swap: agentTurns(12) });
  await expect(pane.body.getByText("Answer 11", { exact: true })).toBeInViewport();
  pane.host.publishAgentPane(pane.session.address, {
    ...turn,
    type: "user-message",
    itemId: "ask",
    text: "inspect",
  });
  pin(pane, "short", {});
  pin(pane, "tall", {
    detail: Array.from({ length: 40 }, (_, n) => `Line ${n} of the evidence.`).join("\n\n"),
  });
  pane.host.publishAgentPane(pane.session.address, {
    ...turn,
    type: "item-completed",
    itemType: "agentMessage",
    itemId: "reply",
    status: "completed",
    text: "Done.",
  });
  const card = pane.body.locator(".agent-finding");
  await expect(card.locator(".agent-finding-dot")).toHaveCount(2);
  await card.scrollIntoViewIfNeeded();
  await frames(page, 2);
  const top = async () => (await card.boundingBox())!.y - (await pane.body.boundingBox())!.y;
  const before = await top();

  await card.getByRole("button", { name: "Next Finding", exact: true }).click();
  await expect(card.locator(".agent-finding-id")).toHaveText("tall");
  await frames(page, 3);
  expect(Math.abs((await top()) - before)).toBeLessThanOrEqual(1);
  await card.getByRole("button", { name: "Previous Finding", exact: true }).click();
  await expect(card.locator(".agent-finding-id")).toHaveText("short");
  await frames(page, 3);
  expect(Math.abs((await top()) - before)).toBeLessThanOrEqual(1);
});

test("a finding's table fills more of a tall pane, and a large wheel notch passes no unseen row", async ({
  page,
  openPanes,
}) => {
  await page.setViewportSize({ width: 1280, height: 1600 });
  const pane = await openPanes({ table: [] });
  const note = "a long evidence sentence that wraps across lines ".repeat(3);
  const rows = Array.from({ length: 40 }, (_, n) => [String(n), note]);
  const columns = [
    { name: "Row", type: "text" },
    { name: "Note", type: "text" },
  ];
  pin(pane, "evidence", { table: { replacementCount: 0, firstRowId: 0, columns, rows } });
  const body = pane.body.locator(".agent-table-body");
  await expect(body.locator(".agent-table-row").first()).toBeVisible();
  expect(await body.evaluate((element) => element.clientHeight)).toBeGreaterThan(270);
  const shown = () =>
    body.evaluate((element) => {
      const top = element.querySelector(".agent-table-head")!.getBoundingClientRect().bottom;
      const bottom = element.getBoundingClientRect().bottom;
      return [...element.querySelectorAll<HTMLElement>(".agent-table-item")]
        .filter((item) => {
          const box = item.getBoundingClientRect();
          return box.bottom > top && box.top < bottom;
        })
        .map((item) => Number(item.dataset.index))
        .sort((a, b) => a - b);
    });

  await body.hover();
  for (const notch of [2000, -2000]) {
    const before = await shown();
    await page.mouse.wheel(0, notch);
    await body.evaluate(untilStill);
    const after = await shown();
    expect(after).not.toEqual(before);
    if (notch > 0) expect(after[0]).toBeLessThanOrEqual(before.at(-1)!);
    else expect(after.at(-1)).toBeGreaterThanOrEqual(before[0]!);
  }
});
