import { readFile, writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Page } from "@playwright/test";
import { clickIntoEditor, openFile, pressLineEnd, pressLineStart } from "../harness/actions";
import { expect, test } from "../harness/fixtures";

test.use({ markdownView: "preview" });

const preview = (page: Page) => page.locator(".editor-preview-body");
const input = (page: Page) => page.locator(".wv-preview-block-input");

test("a table of contents jumps to the requested repeated heading after an edit", async ({
  page,
  weavie,
}) => {
  const text =
    "[Installation details](#installation-1)\n\n## Installation\n\n" +
    Array.from({ length: 40 }, (_, index) => `Prerequisite ${index}\n\n`).join("") +
    "## Setup\n";
  await writeFile(join(weavie.workspace, "guide.md"), text);
  await openFile(page, "guide.md");
  const body = preview(page);
  await body.getByRole("heading", { name: "Setup" }).click();
  await input(page).fill("## Installation");
  await input(page).press("Escape");
  const link = body.getByRole("link", { name: "Installation details" });
  await link.scrollIntoViewIfNeeded();
  const destination = body.getByRole("heading", { name: "Installation", exact: true }).nth(1);
  await expect(destination).not.toBeInViewport();
  await link.click();
  await expect(destination).toBeInViewport();
});

// Flake 2026-12-13 (macOS): https://github.com/kapps/weavie/actions/runs/49048431273/job/150874431581 — macOS End scrolls
// and leaves the caret where the click put it ("- S|hip"); every line-end now goes through pressLineEnd (⌘→ on macOS).
test("continuing a parent list item preserves its nested tasks and the next sibling", async ({
  page,
  weavie,
}) => {
  const path = join(weavie.workspace, "release.md");
  const tasks = "- Ship desktop\n  - Sign installer\n  - Publish notes\n- Ship mobile\n";
  await writeFile(path, tasks);
  await openFile(page, "release.md");
  const desktop = preview(page).locator("li").first();
  await desktop.click({ position: { x: 12, y: 8 } });
  await expect(input(page)).toHaveValue("- Ship desktop");
  await pressLineEnd(page);
  await input(page).press("Enter");
  await expect(input(page)).toHaveValue("- ");
  await page.keyboard.type("Update website");
  await input(page).press("Escape");
  await expect(desktop.locator("li")).toHaveText(["Sign installer", "Publish notes"]);
  await expect
    .poll(() => readFile(path, "utf8"))
    .toBe(tasks.replace("- Ship mobile", "- Update website\n- Ship mobile"));
});

test("Enter continues the last list item typed in a multiline edit", async ({ page, weavie }) => {
  const path = join(weavie.workspace, "rollout.md");
  await writeFile(path, "1. Build\n2. Archive\n");
  await openFile(page, "rollout.md");
  await preview(page).getByText("Build", { exact: true }).click();
  await pressLineEnd(page);
  await input(page).press("Shift+Enter");
  await input(page).pressSequentially("2. Publish");
  await input(page).press("Enter");
  await expect(input(page)).toHaveValue("3. ");
  await input(page).pressSequentially("Announce");
  await input(page).press("Escape");
  await expect
    .poll(() => readFile(path, "utf8"))
    .toBe("1. Build\n2. Publish\n3. Announce\n2. Archive\n");
});

// Markdown opens rendered; a clicked block shows its source in place and writes straight to the working copy.
test("markdown opens as a preview whose blocks edit in place", async ({ page }) => {
  await openFile(page, "README.md");
  await expect(preview(page).locator("strong")).toHaveText("world");

  await preview(page).locator("strong").click();
  await expect(input(page)).toBeFocused();
  await expect(input(page)).toHaveValue(/\*\*world\*\*/);
  await pressLineEnd(page);
  await input(page).pressSequentially(" and *more*");
  await page.keyboard.press("Escape");

  await expect(input(page)).toBeHidden();
  await expect(preview(page).locator("em", { hasText: "more" })).toBeVisible();

  await page.locator(".editor-preview-toggle").click();
  await expect(page.locator(".view-lines")).toContainText("and *more*");
});

// A diagram swaps to its text on click and re-renders from the edited source.
test("a mermaid diagram edits as text and re-renders", async ({ page }) => {
  await openFile(page, "README.md");
  const diagram = preview(page).locator(".mermaid-rendered > svg");
  await expect(diagram).toBeVisible({ timeout: 15_000 });

  await diagram.click();
  await expect(input(page)).toHaveValue(/```mermaid/);
  await expect(diagram).toBeHidden();
  await page.keyboard.press("Escape");
  await expect(diagram).toBeVisible();
});

// Enter at the end of a block continues below it; empty blocks leave no trace.
test("enter adds a block and an abandoned one disappears", async ({ page }) => {
  await openFile(page, "README.md");
  const heading = preview(page).locator("h1").first();
  await heading.click();
  await pressLineEnd(page);
  await page.keyboard.press("Enter");
  await expect(input(page)).toHaveValue("");
  await page.keyboard.type("Fresh paragraph");
  await page.keyboard.press("Enter");
  await expect(input(page)).toHaveValue("");
  await page.keyboard.press("Escape");

  await expect(preview(page).locator("p", { hasText: "Fresh paragraph" })).toBeVisible();
  await expect(input(page)).toBeHidden();
});

// The block edit is one undo step on the same working copy, reachable from the rendered view.
test("undo and redo from the preview act on the edited block", async ({ page }) => {
  await openFile(page, "README.md");
  await preview(page).locator("strong").click();
  await pressLineEnd(page);
  await input(page).pressSequentially(" undone");
  await page.keyboard.press("Escape");
  await expect(preview(page)).toContainText("undone");

  await page.keyboard.press("ControlOrMeta+z");
  await expect(preview(page)).not.toContainText("undone");
  await expect(preview(page).locator("strong")).toHaveText("world");
  await expect(
    preview(page)
      .locator(".md-unit")
      .filter({ has: page.locator("strong") }),
  ).toBeFocused();
  await page.keyboard.press("ControlOrMeta+Shift+z");
  await expect(preview(page)).toContainText("undone");
});

// The Source toggle is per-file and wins over the default.
test("toggling to source shows Monaco for that file", async ({ page }) => {
  await openFile(page, "README.md");
  await expect(preview(page)).toBeVisible();
  await page.locator(".editor-preview-toggle").click();
  await clickIntoEditor(page);
  await expect(preview(page)).toBeHidden();
});

// Removing a new item keeps the blank line that separates the list from what follows it.
test("an abandoned list item leaves the list and next paragraph apart", async ({ page }) => {
  await openFile(page, "tasks.md");
  await preview(page).locator("li", { hasText: "third" }).click();
  await pressLineEnd(page);
  await page.keyboard.press("Enter");
  await expect(input(page)).toHaveValue("- ");
  await page.keyboard.press("Enter");
  await expect(input(page)).toHaveValue("");
  await page.keyboard.type("After the list");
  await page.keyboard.press("Escape");
  await expect(preview(page).locator("li")).toHaveCount(3);
  await expect(preview(page).locator("p", { hasText: "After the list" })).toBeVisible();
});

// Document HTML posing as an editable block can't reach the file through a forged line range.
test("raw HTML can't forge an editable block", async ({ page, weavie }) => {
  const path = join(weavie.workspace, "forged.md");
  const text = 'Real\n\n<div class="md-block" data-md-start="0" data-md-end="9">Forged</div>\n';
  await writeFile(path, text);
  await openFile(page, "forged.md");
  await preview(page).getByText("Forged").click();
  await expect(input(page)).toHaveValue(/<div class="md-block"/);
  await page.keyboard.press("Escape");
  await expect(input(page)).toBeHidden();
  expect(await readFile(path, "utf8")).toBe(text);
});

// A link to a line lands on that block in the rendered document, not on Monaco underneath.
test("a line-targeted open reveals the block in the preview", async ({ page, weavie }) => {
  const filler = Array.from({ length: 80 }, (_, index) => `Paragraph ${index}`).join("\n\n");
  await writeFile(join(weavie.workspace, "long.md"), `${filler}\n\n## Target\n`);
  await writeFile(join(weavie.workspace, "jump.md"), "[go](./long.md:161)\n");
  await openFile(page, "jump.md");
  await preview(page).getByRole("link", { name: "go" }).click();
  await expect(preview(page).getByRole("heading", { name: "Target" })).toBeInViewport();
});

// A list item edits alone, Enter continues the list, and the arrows walk between blocks.
test("list items edit individually and arrows move between blocks", async ({ page }) => {
  await openFile(page, "tasks.md");
  await preview(page).locator("li", { hasText: "second" }).click();
  await expect(input(page)).toHaveValue("- second");
  await pressLineEnd(page);
  await page.keyboard.press("Enter");
  await expect(input(page)).toHaveValue("- ");
  await page.keyboard.type("inserted");
  await page.keyboard.press("ArrowDown");
  await expect(input(page)).toHaveValue("- third");
  await pressLineStart(page);
  await page.keyboard.press("ArrowUp");
  await expect(input(page)).toHaveValue("- inserted");
  await page.keyboard.press("Escape");
  await expect(preview(page).locator("li")).toHaveText(["first", "second", "inserted", "third"]);
});

// Another writer moving the block keeps the open editor attached; rewriting the block itself closes it loudly.
test("an open block follows outside edits and yields when overwritten", async ({
  page,
  weavie,
}) => {
  await openFile(page, "tasks.md");
  await preview(page).locator("li", { hasText: "second" }).click();
  await expect(input(page)).toHaveValue("- second");

  const path = join(weavie.workspace, "tasks.md");
  await writeFile(path, "# Added\n\n- first\n- second\n- third\n");
  await expect(preview(page).locator("h1", { hasText: "Added" })).toBeVisible();
  await expect(input(page)).toBeFocused();
  await pressLineEnd(page);
  await input(page).pressSequentially("!");
  await expect.poll(() => readFile(path, "utf8")).toContain("- second!\n");

  await writeFile(path, "# Added\n\nAll replaced\n");
  await expect(page.getByText("changed outside the preview")).toBeVisible();
  await expect(input(page)).toBeHidden();
  await expect(preview(page)).toContainText("All replaced");
});

test("overwriting an open status never redirects typing into another team's identical status", async ({
  page,
  weavie,
}) => {
  const path = join(weavie.workspace, "release-status.md");
  const statuses = "## Desktop\n\nStatus: pending.\n\n## Mobile\n\nStatus: pending.\n";
  await writeFile(path, statuses);
  await openFile(page, "release-status.md");
  await preview(page).getByText("Status: pending.", { exact: true }).first().click();
  await expect(input(page)).toBeFocused();

  const updated = statuses.replace("Status: pending.", "Status: approved.");
  await writeFile(path, updated);
  await expect(preview(page).getByText("Status: approved.", { exact: true })).toBeVisible();
  await expect(input(page)).toBeHidden();
  await expect(page.getByText("changed outside the preview")).toBeVisible();
  await expect(preview(page).locator("p")).toHaveText(["Status: approved.", "Status: pending."]);
  expect(await readFile(path, "utf8")).toBe(updated);
});

// Opening a block keeps it on the page: the text below stays put and a heading stays heading-sized.
test("opening a block barely moves the page", async ({ page }) => {
  await openFile(page, "README.md");
  await expect(preview(page).locator(".mermaid-rendered > svg")).toBeVisible({ timeout: 15_000 });
  const below = preview(page).locator("pre.hljs").first();
  const before = await below.boundingBox();
  await preview(page).locator("strong").click();
  await expect(input(page)).toBeFocused();
  const after = await below.boundingBox();
  expect(Math.abs((after?.y ?? 0) - (before?.y ?? 0))).toBeLessThan(4);
});
