import type { Page } from "@playwright/test";
import { expect, test } from "../harness/fixtures";
import { prCard } from "../harness/pull-request";
import { openPullRequest } from "../harness/review";
import {
  awaitReviewScrollSettled,
  expectUnobscuredLine,
  reviewScroll,
} from "../harness/review-scroll";

test.use({ prScenario: true });

const greeting = (page: Page) => prCard(page, "Why change this greeting?");

test.beforeEach(async ({ page }) => {
  await openPullRequest(page);
  await expect(greeting(page)).toBeAttached();
});

async function approachFromAbove(page: Page, reached: () => Promise<boolean>): Promise<void> {
  const scrollbar = page.getByRole("scrollbar", { name: "Review scroll position" });
  await scrollbar.press("Home");
  while (!(await reached())) {
    const { top, maximum } = await reviewScroll(page);
    expect(top, "the incoming target must become visible").toBeLessThan(maximum);
    await scrollbar.press("ArrowDown");
  }
}

test("a wheel tick over a comment on the incoming file moves the review as far as one over code", async ({
  page,
}) => {
  const thread = greeting(page);

  // Approach the boundary until the incoming thread is under a pointer near the bottom of the review.
  const viewport = (await page.locator(".unified-review-diffs").boundingBox())!;
  const x = viewport.x + viewport.width / 2;
  const y = viewport.y + viewport.height - 40;
  const atThread = () =>
    thread.evaluate((node, [x, y]) => node.contains(document.elementFromPoint(x, y)), [x, y]);
  await approachFromAbove(page, atThread);

  const start = (await reviewScroll(page)).top;
  const wheel = async (pointerX: number, delta: number) => {
    await page.mouse.move(pointerX, y);
    await page.mouse.wheel(0, delta);
    await awaitReviewScrollSettled(page);
    return (await reviewScroll(page)).top;
  };
  const codeX = (await thread.boundingBox())!.x - 8;
  const afterCode = await wheel(codeX, 60);
  expect(afterCode).toBeGreaterThan(start);
  for (let pass = 0; pass < 2; pass++) {
    expect(await wheel(codeX, -60)).toBe(start);
    expect(await atThread()).toBe(true);
    expect(await wheel(x, 60)).toBe(afterCode);
  }
});

test("opening Reply in an incoming file scrolls only enough to show the expanded thread", async ({
  page,
}) => {
  const thread = greeting(page);
  const reply = thread.locator(".weavie-pr-reply-stub");
  await approachFromAbove(page, () =>
    reply.evaluate((button) => {
      const rect = button.getBoundingClientRect();
      return button.contains(document.elementFromPoint(rect.x + rect.width / 2, rect.bottom - 1));
    }),
  );

  const zone = page.locator(".weavie-zone-card", { has: thread });
  const before = (await zone.boundingBox())!;
  await reply.click();
  const input = thread.locator(".weavie-pr-composer-input");
  await expect(input).toBeFocused();
  await awaitReviewScrollSettled(page);
  const after = (await zone.boundingBox())!;
  const viewport = (await page
    .locator(".unified-review-diffs > .monaco-scrollable-element")
    .boundingBox())!;
  const bottom = viewport.y + viewport.height;
  const composer = (await input.boundingBox())!;
  expect(composer.y + composer.height).toBeLessThanOrEqual(bottom + 1);
  expect(after.y).toBeGreaterThanOrEqual(Math.min(before.y, bottom - after.height) - 1);
});

test("ArrowDown reveals the line after an incoming thread at the bottom of the review", async ({
  page,
}) => {
  const thread = greeting(page);
  const file = page.locator(".unified-review-file", { has: thread });
  const line = file.locator(".view-line", { hasText: "Hi there" });
  await approachFromAbove(page, () =>
    line.evaluateAll(([row]) => {
      if (row === undefined) return false;
      const rect = row.getBoundingClientRect();
      return row.contains(document.elementFromPoint(rect.x + 4, rect.bottom - 1));
    }),
  );
  await line.click({ position: { x: 4, y: 4 } });
  await page.keyboard.press("ArrowDown");
  await awaitReviewScrollSettled(page);
  const next = file.locator(".view-line", { hasText: /^}/ });
  await expectUnobscuredLine(next);
  const { top, maximum } = await reviewScroll(page);
  expect(top, "revealing the next line should leave the rest of the file below it").toBeLessThan(
    maximum,
  );
});
