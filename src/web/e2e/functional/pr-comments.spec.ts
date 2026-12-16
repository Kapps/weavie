import type { Page } from "@playwright/test";
import { clickIntoEditor, runCommand } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { prCard as card, openCommentedFile } from "../harness/pull-request";
import { openPullRequest } from "../harness/review";
import { awaitReviewScrollSettled, reviewScroll } from "../harness/review-scroll";

// Inline PR review threads: cards in a layer beside Monaco (not view-zone DOM), sized to the visible code,
// with keyboard reply / new comment / edit round-tripping through the stubbed comment store.
test.use({ prScenario: true });

// Puts the caret on `line` of the focused editor.
async function goToLine(page: Page, line: number): Promise<void> {
  await clickIntoEditor(page);
  await page.keyboard.press("ControlOrMeta+Home");
  for (let i = 1; i < line; i++) await page.keyboard.press("ArrowDown");
}

test("a thread fits the visible editor and reserves its own space below its line", async ({
  page,
}) => {
  await openCommentedFile(page);
  const thread = card(page, "Why change this greeting?");
  const editor = await page.locator(".monaco-editor").first().boundingBox();
  const box = await thread.boundingBox();
  expect(editor).not.toBeNull();
  expect(box).not.toBeNull();
  if (editor && box) {
    expect(box.x).toBeGreaterThan(editor.x);
    expect(box.x + box.width).toBeLessThanOrEqual(editor.x + editor.width);
  }
  // The forge's profile photo renders; the viewer (no photo) gets a monogram.
  await expect(thread.locator("img.weavie-pr-avatar")).toHaveJSProperty("complete", true);
  expect(
    await thread
      .locator("img.weavie-pr-avatar")
      .evaluate((img: HTMLImageElement) => img.naturalWidth),
  ).toBeGreaterThan(0);
  await expect(thread.locator(".weavie-pr-card-foot span.weavie-pr-avatar")).toHaveText("Y");
  // The card sits below line 2 — the code after it is pushed down, never painted over.
  const below = page.locator(".monaco-editor .view-line", { hasText: "const message" }).first();
  await expect
    .poll(async () => {
      const card = await thread.boundingBox();
      return ((await below.boundingBox())?.y ?? 0) - ((card?.y ?? 0) + (card?.height ?? 0));
    })
    .toBeGreaterThanOrEqual(0);
});

test("a wheel tick over a comment on the incoming file moves the review as far as one over code", async ({
  page,
}) => {
  await openPullRequest(page);
  const thread = card(page, "Why change this greeting?");
  const scrollbar = page.getByRole("scrollbar", { name: "Review scroll position" });
  await expect(thread).toBeAttached();

  // Approach the boundary until the incoming thread is under a pointer near the bottom of the review.
  const viewport = (await page.locator(".unified-review-diffs").boundingBox())!;
  const x = viewport.x + viewport.width / 2;
  const y = viewport.y + viewport.height - 40;
  const atThread = () =>
    thread.evaluate((node, [x, y]) => node.contains(document.elementFromPoint(x, y)), [x, y]);
  await scrollbar.press("Home");
  while (!(await atThread())) {
    const { top, maximum } = await reviewScroll(page);
    expect(top, "the incoming comment must cross the pointer").toBeLessThan(maximum);
    await scrollbar.press("ArrowDown");
  }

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

test("reply from the keyboard: the card grows and the reply renders", async ({ page }) => {
  await openCommentedFile(page);
  const thread = card(page, "Why change this greeting?");
  const before = (await thread.boundingBox())?.height ?? 0;
  await thread.locator(".weavie-pr-reply-stub").click();
  const input = thread.locator(".weavie-pr-composer-input");
  await expect(input).toBeFocused();
  await input.fill("Addressed in the latest push.");
  await input.press("ControlOrMeta+Enter");
  await expect(
    thread.locator(".weavie-pr-comment-body", { hasText: "Addressed in the latest push." }),
  ).toBeVisible({ timeout: 10_000 });
  await expect(thread.locator(".weavie-pr-composer-input")).toHaveCount(0);
  // The review's hunk is untouched: Ctrl+Enter submitted the comment instead of Keeping the change.
  await expect(page.locator(".weavie-inline-added").first()).toBeVisible();
  expect((await thread.boundingBox())?.height ?? 0).toBeGreaterThan(before);
});

test("a new comment on a PR line posts, then its author can edit it", async ({ page }) => {
  await openCommentedFile(page);
  await goToLine(page, 5);
  await runCommand(page, "Comment on Line (Pull Request)");
  const draft = page.locator(".weavie-pr-card-draft");
  const input = draft.locator(".weavie-pr-composer-input");
  await expect(input).toBeFocused();
  await input.fill("Nit: keep the period.");
  await input.press("ControlOrMeta+Enter");
  const posted = card(page, "Nit: keep the period.");
  await expect(posted).toBeVisible({ timeout: 10_000 });
  await expect(draft).toHaveCount(0);

  await posted.locator(".weavie-pr-comment").hover();
  await posted.getByRole("button", { name: "Edit comment" }).click();
  // Editing swaps the body for the composer, so the card is found by its (only) open comment box.
  const edit = page.locator(".weavie-pr-card .weavie-pr-composer-input");
  await expect(edit).toHaveValue("Nit: keep the period.");
  await edit.fill("Nit: keep the trailing period.");
  await edit.press("ControlOrMeta+Enter");
  await expect(card(page, "Nit: keep the trailing period.")).toBeVisible({ timeout: 10_000 });
  // Someone else's comment offers no edit.
  await expect(
    card(page, "Why change this greeting?").getByRole("button", { name: "Edit comment" }),
  ).toHaveCount(0);
});

test("Escape cancels a new comment without touching the review", async ({ page }) => {
  await openCommentedFile(page);
  await goToLine(page, 5);
  await runCommand(page, "Comment on Line (Pull Request)");
  const input = page.locator(".weavie-pr-card .weavie-pr-composer-input");
  await expect(input).toBeFocused();
  await input.press("Escape");
  await expect(page.locator(".weavie-pr-card-draft")).toHaveCount(0);
  await expect(page.locator(".weavie-inline-toolbar")).toBeVisible();
});

test("threads show in the plain editor once the review is closed", async ({ page }) => {
  await openCommentedFile(page);
  await runCommand(page, "Close Diff");
  await expect(page.locator(".weavie-inline-toolbar")).toHaveCount(0, { timeout: 10_000 });
  await expect(card(page, "Why change this greeting?")).toBeVisible();
});

test("typing a long comment keeps every card on its line", async ({ page }) => {
  await openCommentedFile(page);
  await goToLine(page, 5);
  await runCommand(page, "Comment on Line (Pull Request)");
  const input = page.locator(".weavie-pr-card-draft .weavie-pr-composer-input");
  await expect(input).toBeFocused();
  for (let i = 0; i < 8; i++) await input.press(i === 0 ? "a" : "Shift+Enter");
  await input.press("Tab");
  await input.press("Shift+Tab");
  // Nothing inside the card layer scrolled; the draft still sits under line 5, the thread under line 2.
  expect(
    await page
      .locator(".weavie-zone-cards-clip")
      .first()
      .evaluate((el) => el.scrollTop),
  ).toBe(0);
  const line5 = page.locator(".monaco-editor .view-line", { hasText: 'greet("pull request")' });
  const draftTop = (await page.locator(".weavie-pr-card-draft").boundingBox())?.y ?? 0;
  const line5Box = await line5.boundingBox();
  expect(draftTop).toBeGreaterThanOrEqual((line5Box?.y ?? 0) + (line5Box?.height ?? 0) - 1);
});

test("Escape keeps the draft, and the comment command reopens it", async ({ page }) => {
  await openCommentedFile(page);
  const thread = card(page, "Why change this greeting?");
  await thread.locator(".weavie-pr-reply-stub").click();
  const input = thread.locator(".weavie-pr-composer-input");
  await input.fill("Half-written thought");
  await expect(thread.locator(".weavie-pr-button.ui-button-primary")).toBeEnabled();
  await input.press("Escape");
  await expect(input).toHaveCount(0);
  await thread.locator(".weavie-pr-reply-stub").click();
  await expect(thread.locator(".weavie-pr-composer-input")).toHaveValue("Half-written thought");
  await thread.locator(".weavie-pr-composer-input").fill("   ");
  await expect(thread.locator(".weavie-pr-button.ui-button-primary")).toBeDisabled();
});

test("stepping to a collapsed thread expands it, as the comment command does", async ({ page }) => {
  await openCommentedFile(page);
  const thread = card(page, "Why change this greeting?");
  const collapse = async () => {
    await thread.hover();
    await thread.getByRole("button", { name: "Collapse thread" }).click();
    await expect(thread.locator(".weavie-pr-summary")).toBeVisible();
  };
  await collapse();

  await goToLine(page, 6);
  await page.keyboard.press("ControlOrMeta+Alt+BracketLeft");
  await expect(page.locator(".pane-footer .footer-seg", { hasText: "Ln " })).toContainText("Ln 2,");
  await expect(thread).toHaveClass(/weavie-pr-card-current/);
  await expect(thread.locator(".weavie-pr-summary")).toHaveCount(0);

  await collapse();
  await runCommand(page, "Comment on Line (Pull Request)");
  await expect(page.locator(".weavie-pr-summary")).toHaveCount(0);
  await expect(thread.locator(".weavie-pr-composer-input")).toBeFocused();
});

test("commenting on a thread's line while threads are hidden shows them and replies to that thread", async ({
  page,
}) => {
  await openCommentedFile(page);
  const thread = card(page, "Why change this greeting?");
  await runCommand(page, "Toggle Pull Request Comments");
  await expect(thread).toHaveCount(0);

  await goToLine(page, 2);
  await runCommand(page, "Comment on Line (Pull Request)");
  await expect(thread.locator(".weavie-pr-composer-input")).toBeFocused();
  await expect(page.locator(".weavie-pr-card-draft")).toHaveCount(0);
});

test("the gutter + opens a hovered line's comment box, never for a deleted row, and the shortcut does too", async ({
  page,
}) => {
  await openCommentedFile(page);
  const add = page.locator(".weavie-pr-comment-add");
  // A deleted row reports the line below it, which the + must not claim. The zone sits under Monaco's line
  // layer, so the pointer goes to its box rather than the element.
  const removed = await page.locator(".weavie-inline-removed").first().boundingBox();
  await page.mouse.move((removed?.x ?? 0) + 40, (removed?.y ?? 0) + (removed?.height ?? 0) / 2);
  await expect(add).toHaveCount(0);
  await page.locator(".monaco-editor .view-line", { hasText: 'greet("pull request")' }).hover();
  await expect(add).toHaveCount(1);
  await add.hover();
  await expect(page.locator(".monaco-hover:visible")).toContainText(
    /Comment on Line \(Pull Request\) \(.+\)/,
  );
  await add.click();
  const input = page.locator(".weavie-pr-card-draft .weavie-pr-composer-input");
  await expect(input).toBeFocused();
  await input.press("Escape");
  await expect(input).toHaveCount(0);

  await goToLine(page, 5);
  await page.keyboard.press("ControlOrMeta+Alt+KeyC");
  await expect(input).toBeFocused();
});
