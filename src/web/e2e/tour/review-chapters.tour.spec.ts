import { execFileSync } from "node:child_process";
import { appendFile, mkdir, rm, writeFile } from "node:fs/promises";
import { dirname, join } from "node:path";
import type { Page } from "@playwright/test";
import { runCommand } from "../harness/actions";
import { expect, test } from "../harness/fixtures";

// Video tour of review chapters (docs/specs/review-chapters.md).
test.use({
  inference: "workflow",
  automaticInference: true,
  video: { mode: "on", size: { width: 1440, height: 900 } },
  viewport: { width: 1440, height: 900 },
});
test.setTimeout(240_000);

const hold = (page: Page, ms: number) => page.waitForTimeout(ms);
const FILES: Record<string, [string, string]> = {
  "src/core/session.ts": [
    "export function open(id: string) {\n  return { id, state: 'new' };\n}\n\nexport function close(id: string) {\n  return { id, state: 'closed' };\n}\n",
    "export function open(id: string, owner: string) {\n  return { id, owner, state: 'new' };\n}\n\nexport function close(id: string, reason: string) {\n  return { id, state: 'closed', reason };\n}\n\nexport function reopen(id: string) {\n  return open(id, 'system');\n}\n",
  ],
  "src/core/store.ts": [
    "export const store = new Map<string, string>();\n\nexport function put(k: string, v: string) {\n  store.set(k, v);\n}\n",
    "export const store = new Map<string, string>();\n\nexport function put(k: string, v: string) {\n  if (!k) throw new Error('empty key');\n  store.set(k, v);\n}\n\nexport function drop(k: string) {\n  return store.delete(k);\n}\n",
  ],
  "src/core/events.ts": [
    "export type Ev = { name: string };\n\nexport const log: Ev[] = [];\n",
    "export type Ev = { name: string; at: number };\n\nexport const log: Ev[] = [];\n\nexport function emit(name: string) {\n  log.push({ name, at: Date.now() });\n}\n",
  ],
  "src/web/panel.ts": [
    "import { open } from '../core/session';\n\nexport function showPanel() {\n  return open('panel');\n}\n",
    "import { open } from '../core/session';\n\nexport function showPanel(owner: string) {\n  const s = open('panel', owner);\n  return { ...s, visible: true };\n}\n",
  ],
  "src/web/toolbar.ts": [
    "export const buttons = ['save', 'run'];\n\nexport function render() {\n  return buttons.join(' ');\n}\n",
    "export const buttons = ['save', 'run', 'stop'];\n\nexport function render() {\n  return buttons.map((b) => `[${b}]`).join(' ');\n}\n",
  ],
  "src/web/menu.ts": [
    "export const items = ['File', 'Edit'];\n\nexport function count() {\n  return items.length;\n}\n",
    "export const items = ['File', 'Edit', 'View'];\n\nexport function count() {\n  return items.filter(Boolean).length;\n}\n",
  ],
  "tests/session.test.ts": [
    "import { open } from '../src/core/session';\n\ntest('open', () => {\n  expect(open('a').state).toBe('new');\n});\n",
    "import { open, close, reopen } from '../src/core/session';\n\ntest('open', () => {\n  expect(open('a', 'me').state).toBe('new');\n});\n\ntest('close', () => {\n  expect(close('a', 'done').reason).toBe('done');\n});\n\ntest('reopen', () => {\n  expect(reopen('a').owner).toBe('system');\n});\n",
  ],
  "tests/store.test.ts": [
    "import { put, store } from '../src/core/store';\n\ntest('put', () => {\n  put('a', 'b');\n  expect(store.get('a')).toBe('b');\n});\n",
    "import { put, drop, store } from '../src/core/store';\n\ntest('put', () => {\n  put('a', 'b');\n  expect(store.get('a')).toBe('b');\n});\n\ntest('empty key', () => {\n  expect(() => put('', 'b')).toThrow();\n});\n\ntest('drop', () => {\n  put('x', 'y');\n  expect(drop('x')).toBe(true);\n});\n",
  ],
  "docs/sessions.md": [
    "# Sessions\n\nA session has an id.\n",
    "# Sessions\n\nA session has an id and an owner.\n\nClosing a session records why it closed. A closed session can be reopened by the system.\n",
  ],
  "docs/store.md": [
    "# Store\n\nKeys map to values.\n",
    "# Store\n\nKeys map to values. Empty keys are refused.\n\nUse `drop` to remove a key.\n",
  ],
};
const PLAN = {
  chapters: [
    {
      title: "Sessions get an owner",
      files: [4, 3, 7],
      brief:
        "Opening a session records the owner supplied by the panel.\n\nClosing records a reason. Reopening starts a session owned by the system.",
      concepts: [
        { name: "Session owner", what: "The name of whoever opened a session.", from: 0 },
        { name: "Event log", what: "A timestamped list of what happened.", from: 0 },
      ],
    },
    {
      title: "The store refuses empty keys",
      files: [5],
      brief:
        "The store rejects an empty key before writing a value. Its new drop operation removes a key and reports whether it existed.",
      concepts: [
        { name: "Guard clause", what: "An early throw that keeps bad input out.", from: 0 },
        { name: "Session owner", what: "Who opened the session, set in chapter 1.", from: 1 },
      ],
    },
    {
      title: "Toolbar and menu follow along",
      files: [8, 6],
      brief:
        "The toolbar gains a Stop button and renders button names in brackets. The menu adds View and lists its entries one per line.",
      concepts: [
        { name: "Render", what: "Turns the button list into one line of text.", from: 0 },
        { name: "Guard clause", what: "The empty-key check from chapter 2.", from: 2 },
        { name: "Session owner", what: "Passed through by the panel.", from: 1 },
      ],
    },
    {
      title: "Tests and docs that pin it down",
      files: [9, 10, 1, 2],
      brief:
        "Session tests cover the close reason and the owner assigned on reopen.\n\nStore tests and documentation describe which keys the store accepts and what deleting a key returns.",
      concepts: [
        { name: "Reopen", what: "Opening a closed session again as the system.", from: 1 },
        { name: "Drop", what: "Removes a key and says whether it existed.", from: 2 },
      ],
    },
  ],
};

const git = (cwd: string, ...args: string[]): void => {
  execFileSync(
    "git",
    [
      "-c",
      "user.email=e2e@example.com",
      "-c",
      "user.name=Weavie E2E",
      "-c",
      "commit.gpgsign=false",
      ...args,
    ],
    { cwd, stdio: "ignore" },
  );
};
async function useTheme(page: Page, appearance: "dark" | "light"): Promise<void> {
  await runCommand(page, "Select Color Theme…");
  const picker = page.getByRole("dialog", { name: "Select Color Theme" });
  await picker.getByLabel("Theme appearance").selectOption(appearance);
  const filter = picker.getByRole("combobox", { name: "Filter themes", exact: true });
  await filter.fill(appearance === "dark" ? "Weavie Dark" : "Weavie Light");
  await filter.press("Enter");
  await expect(page.locator("html")).toHaveAttribute("data-theme-type", appearance);
}
const names = (page: Page): Promise<string[]> =>
  page.locator(".unified-review-file .unified-review-file-leaf").allTextContents();
async function dismissToasts(page: Page): Promise<void> {
  const close = page.locator(".toast:not(.leaving) .toast-close");
  while ((await close.count()) > 0) await close.first().click();
}
async function scrollReview(page: Page, dy: number, steps: number): Promise<void> {
  const box = await page
    .locator(".unified-review .review-chapter-heading, .unified-review-file")
    .first()
    .boundingBox();
  if (!box) throw new Error("no review");
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
  for (let i = 0; i < steps; i++) {
    await page.mouse.wheel(0, dy / steps);
    await page.waitForTimeout(60);
  }
}

test("Review chapters tour", async ({ page, weavie }) => {
  const ws = weavie.workspace;
  await useTheme(page, "dark");
  await appendFile(join(ws, ".git", "info", "exclude"), "inference-*\n");
  for (const [p, [before]] of Object.entries(FILES)) {
    await mkdir(dirname(join(ws, p)), { recursive: true });
    await writeFile(join(ws, p), before);
  }
  git(ws, "add", "-A");
  git(ws, "commit", "-q", "-m", "base");
  for (const [p, [, after]] of Object.entries(FILES)) await writeFile(join(ws, p), after);
  await writeFile(join(ws, "inference-answer.json"), JSON.stringify(PLAN));
  await writeFile(join(ws, "inference-hold"), "");
  await runCommand(page, "Diff Against HEAD");
  await runCommand(page, "Show Session Overview");
  const order = page.locator(".review-order-switch");
  await expect(order).toBeVisible({ timeout: 30_000 });
  await dismissToasts(page);
  await page
    .locator(".unified-review")
    .click({ position: { x: 5, y: 5 } })
    .catch(() => {});
  await page.keyboard.press("Control+3");
  await hold(page, 800);

  // (1) Files in path order.
  await expect.poll(async () => (await names(page)).length).toBeGreaterThan(3);
  await hold(page, 3500);

  // (2) Ask for chapters; the review stays usable while the plan is made.
  await order.getByRole("button", { name: "Show Chapters" }).hover();
  await hold(page, 800);
  await order.getByRole("button", { name: "Show Chapters" }).click();
  await expect(page.locator(".review-order-status")).toContainText("Making chapters");
  await hold(page, 3500);
  await scrollReview(page, 900, 12);
  await hold(page, 1200);
  await scrollReview(page, -2000, 12);
  await hold(page, 1500);
  await expect(page.getByRole("button", { name: "Stop", exact: true })).toBeVisible();
  await rm(join(ws, "inference-hold"));

  // (3) The plan lands: chapters in Changes.
  const chaptersButton = order.getByRole("button", { name: "Show Chapters" });
  await expect(chaptersButton).toHaveClass(/ready/, { timeout: 30_000 });
  await hold(page, 3500);
  if ((await chaptersButton.getAttribute("aria-pressed")) !== "true") {
    // The reader had scrolled, so the plan waits as "Chapters ready" until asked for.
    await chaptersButton.click();
  }
  await expect(chaptersButton).toHaveAttribute("aria-pressed", "true");
  const rows = page.locator(".unified-review-tree-row.chapter");
  await expect(rows).toHaveCount(4);
  await hold(page, 3000);
  // (4) Choosing a chapter opens it in the list and brings its heading up; the bar names the chapter being read.
  await rows.first().click();
  await expect(page.locator(".review-chapter-heading").first()).toBeInViewport();
  await hold(page, 4000);
  await scrollReview(page, 1400, 28);
  await hold(page, 2500);
  await scrollReview(page, 1400, 28);
  await hold(page, 2500);
  await expect(page.locator(".review-chapter-bar-title")).not.toHaveText("");

  // (5) Keep Chapter on the chapter being read.
  await page.locator(".review-chapter-bar").getByRole("button", { name: "Keep Chapter" }).click();
  // The kept chapter is marked reviewed and the bar moves on to the next one.
  await expect(page.locator(".unified-review-tree-row.chapter.reviewed")).toHaveCount(1);
  await hold(page, 3500);

  // (6) One Chapter: choose the third chapter.
  await order.getByRole("button", { name: "Show One Chapter" }).click();
  await hold(page, 2000);
  await runCommand(page, "Show Session Overview");
  await expect(rows.nth(2)).toBeInViewport();
  await hold(page, 1500);
  await rows.nth(2).click();
  await expect.poll(() => names(page)).toEqual(["toolbar.ts", "menu.ts"]);
  await hold(page, 4000);

  // (7) Back to files.
  await order.getByRole("button", { name: "Show Files by Path" }).click();
  await expect.poll(async () => (await names(page)).length).toBeGreaterThan(3);
  await hold(page, 3500);
});
