import { expect } from "@playwright/test";
import { type AgentPane, agentTurns, iPhone, test, wheelUp } from "./harness/agent-pane";
import { frames } from "./harness/render-budget";
import { expectNotchesPassNoRow, wrappedTable } from "./harness/table-wheel";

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

test.describe("finding navigation on a phone", () => {
  test.use(iPhone);

  test("the selected dot and labels stay visible when the phone narrows", async ({
    page,
    openPanes,
  }) => {
    const pane = await openPanes({ narrow: [] });
    await page.getByRole("button", { name: "Agent", exact: true }).tap();
    for (let n = 1; n <= 20; n++) pin(pane, `finding-${n}`, {});
    pane.host.publishAgentPane(pane.session.address, {
      ...turn,
      type: "item-completed",
      itemType: "findingUpdate",
      itemId: "update",
      blockId: "finding-20",
    });
    const card = pane.body.locator(".agent-finding");
    const count = card.locator(".agent-finding-count");
    const next = card.getByRole("button", { name: "Next Finding", exact: true });
    await expect(count).toHaveText("1 of 20");
    await page.setViewportSize({ width: 680, height: 390 });
    const current = card.locator(".agent-finding-dot.current");
    await card.getByRole("button", { name: /^Finding 20:/ }).tap();
    await expect(count).toHaveText("20 of 20");
    await expect(current).toBeInViewport({ ratio: 1 });
    await page.setViewportSize({ width: 360, height: 844 });
    await expect(current).toBeInViewport({ ratio: 1 });
    await card.getByRole("button", { name: "Previous Finding", exact: true }).tap();
    await expect(count).toHaveText("19 of 20");
    await expect(current).toBeInViewport({ ratio: 1 });
    await next.tap();
    await expect(count).toHaveText("20 of 20");
    await expect(card.locator(".agent-finding-updated-mark")).toBeInViewport({ ratio: 1 });
    await expect(current).toBeInViewport({ ratio: 1 });
    for (const selector of [".agent-entry-label", ".agent-finding-id", ".agent-finding-count"]) {
      const label = card.locator(selector);
      await expect(label).toBeInViewport({ ratio: 1 });
      expect((await label.boundingBox())!.width).toBeGreaterThan(0);
    }
  });
});

async function shortAndTallFindings(pane: AgentPane) {
  await expect(pane.body.getByText("Answer 11", { exact: true })).toBeInViewport();
  pane.host.publishAgentPane(pane.session.address, {
    ...turn,
    type: "user-message",
    itemId: "ask",
    text: "inspect",
  });
  const card = pane.body.locator(".agent-finding");
  pin(pane, "short", {});
  await expect(card.locator(".agent-finding-id")).toHaveText("short");
  pin(pane, "tall", {
    detail: Array.from({ length: 40 }, (_, n) => `Line ${n} of the evidence.`).join("\n\n"),
  });
  await expect(card.locator(".agent-finding-dot")).toHaveCount(2);
  return card;
}

for (const mode of ["pinned", "following"]) {
  test(`switching to a taller finding stays at the bottom while ${mode}`, async ({
    page,
    openPanes,
  }) => {
    const pane = await openPanes({ swap: agentTurns(12) });
    const card = await shortAndTallFindings(pane);
    const latest = page.getByRole("button", { name: "Jump to latest" });
    await expect(latest).not.toContainText("New output");
    if (mode === "following") {
      await wheelUp(pane, 180, 0);
      await expect(latest).not.toContainText("New output");
      await pane.body.press("End");
      await expect(latest).toHaveCount(0);
    }
    const offset = () => pane.body.evaluate((el) => el.scrollTop);
    expect(await offset()).toBe(0);
    await card.getByRole("button", { name: "Next Finding", exact: true }).click();
    await expect(card.getByText("Line 39 of the evidence.", { exact: true })).toBeInViewport();
    await frames(page, 2);
    expect(await offset()).toBe(0);
    await expect(latest).toHaveCount(0);
  });
}

test("showing a taller finding above the bottom keeps the card's top where the reader sees it", async ({
  page,
  openPanes,
}) => {
  const pane = await openPanes({ swap: agentTurns(12) });
  const card = await shortAndTallFindings(pane);
  longReply(pane, "after");
  const latest = page.getByRole("button", { name: "Jump to latest" });
  await expect(latest).toContainText("New output");
  await expect(card).toBeInViewport();
  // Read once the card's height transition has ended: mid-transition, layout is ahead of the pane's correction.
  const top = async () => {
    await expect
      .poll(() => card.evaluate((element) => element.getAnimations({ subtree: true }).length))
      .toBe(0);
    await frames(page, 2);
    return (await card.boundingBox())!.y - (await pane.body.boundingBox())!.y;
  };
  const before = await top();
  expect(await pane.body.evaluate((el) => -el.scrollTop)).toBeGreaterThan(1);

  await card.getByRole("button", { name: "Next Finding", exact: true }).click();
  await expect(card.locator(".agent-finding-id")).toHaveText("tall");
  expect(Math.abs((await top()) - before)).toBeLessThanOrEqual(1);
  await card.getByRole("button", { name: "Previous Finding", exact: true }).click();
  await expect(card.locator(".agent-finding-id")).toHaveText("short");
  expect(Math.abs((await top()) - before)).toBeLessThanOrEqual(1);
  await expect(latest).toContainText("New output");
});

test("a finding's table fills more of a tall pane, and a large wheel notch passes no unseen row", async ({
  page,
  openPanes,
}) => {
  await page.setViewportSize({ width: 1280, height: 1600 });
  const pane = await openPanes({ table: [] });
  pin(pane, "evidence", { table: { replacementCount: 0, firstRowId: 0, ...wrappedTable(40) } });
  const body = pane.body.locator(".agent-table-body");
  await expect(body.locator(".agent-table-row").first()).toBeVisible();
  const paneHeight = await page
    .locator(".agent-surface")
    .evaluate((element) => element.clientHeight);
  expect(
    await body.evaluate((element) => parseFloat(getComputedStyle(element).maxHeight)),
  ).toBeCloseTo(paneHeight * 0.85, 0);
  expect(await body.evaluate((element) => element.clientHeight)).toBeGreaterThan(270);
  await expectNotchesPassNoRow(page, body);
});

test("stepping to a finding with a wrapped table draws its final height in the first frame", async ({
  page,
  openPanes,
}) => {
  const pane = await openPanes({ step: [] });
  pin(pane, "points", { points: [{ head: "Head", text: "Text" }] });
  pin(pane, "evidence", { table: { replacementCount: 0, firstRowId: 0, ...wrappedTable(6) } });
  const card = pane.body.locator(".agent-finding");
  await expect(card.locator(".agent-finding-dot")).toHaveCount(2);
  await expect(card.locator(".agent-finding-id")).toHaveText("points");
  await frames(page, 2);
  // Each frame's card height, read after its layout and observers, just before it paints.
  const heights = await card.evaluate(
    (element) =>
      new Promise<number[]>((resolve) => {
        const seen: number[] = [];
        const sample = () => {
          const observer = new ResizeObserver(() => {
            observer.disconnect();
            seen.push(element.getBoundingClientRect().height);
            if (seen.length < 4) requestAnimationFrame(sample);
            else resolve(seen);
          });
          observer.observe(document.documentElement);
        };
        element.querySelector<HTMLButtonElement>('[aria-label="Next Finding"]')!.click();
        requestAnimationFrame(sample);
      }),
  );
  await expect(card.locator(".agent-finding-id")).toHaveText("evidence");
  expect(new Set(heights).size, `card heights per frame: ${heights}`).toBe(1);
});
