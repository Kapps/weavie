import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Locator, Page } from "@playwright/test";
import { createAcpSession, setFakeAcpMode, submitAcpDraft } from "../harness/acp-session";
import {
  activeSessionSlot,
  expectRevealed,
  openCommandPalette,
  openFile,
  runCommand,
} from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { focusEditor } from "../harness/navigator";
import { persistedActiveTabs } from "../harness/persisted-sessions";
import { decodeTestWebSocketMessage } from "../harness/websocket-codec";

// An agent opens a review in its own session without taking the user from what they are doing. See
// docs/specs/diff-against.md.

const row = (page: Page, slot: string): Locator =>
  page.locator(`.session-panel-row[data-session-slot="${slot}"]`);

const replies = (surface: Locator): Locator =>
  surface.locator(".agent-entry-message.agent-tone-assistant", { hasText: "runCommand:" });

// Without steering a command queues behind the held turn, so the test chooses what is on screen when it runs.
async function holdTurn(page: Page, home: string): Promise<{ surface: Locator; slot: string }> {
  await setFakeAcpMode(page, home, "no-steering");
  const surface = await createAcpSession(page, "feature/background-diff");
  const slot = await activeSessionSlot(page);
  await runCommand(page, "Pin Session Panel");
  await submitAcpDraft(surface, "hold");
  await expect(surface.locator(".agent-working")).toBeVisible();
  return { surface, slot };
}

async function queueCommand(surface: Locator, id: string, args: object): Promise<void> {
  await submitAcpDraft(surface, `mcp:runCommand:${JSON.stringify({ id, args })}`);
  await expect(surface.locator(".agent-compose-queued")).toContainText(id);
}

test("a review an agent opens off screen waits in its session and leaves the viewed one alone", async ({
  page,
  weavie,
}) => {
  const home = await activeSessionSlot(page);
  await writeFile(join(weavie.workspace, "home.md"), "# home\n");
  await openFile(page, "home.md");
  const { surface, slot: background } = await holdTurn(page, weavie.home);
  const worktree = sessionWorktrees(weavie.workspace)[0]!;
  await writeFile(join(worktree, "notes.txt"), "one\ntwo\nChanged for review\n");
  await queueCommand(surface, "weavie.diff.against", { ref: "HEAD" });

  await row(page, home).click();
  await expect(row(page, home)).toHaveClass(/\bactive\b/);
  await focusEditor(page);
  const tabs = page.locator(".editor-tab");
  await expect(tabs).toHaveCount(1);
  await writeFile(join(worktree, "release-hold"), "");
  await expect.poll(() => persistedActiveTabs(weavie.home)).toContain("weavie:review");

  await expect(row(page, home)).toHaveClass(/\bactive\b/);
  await expect(tabs).toHaveCount(1);
  await expect(page.locator(".editor-tab.active")).toContainText("home.md");
  await expect(page.locator(".unified-review-diffs")).toHaveCount(0);
  await page.keyboard.type("uninterrupted");
  await expect(page.locator(".monaco-editor .view-lines").first()).toContainText("uninterrupted");

  await row(page, background).click();
  await expect(page.locator(".editor-tab.active")).toContainText("Review Changes");
  await expect(page.locator(".unified-review-diffs")).toContainText("Changed for review");
  await expect(replies(surface)).toContainText("Opened the diff");
});

for (const shown of [false, true]) {
  test(`a changed file an agent opens off screen is at its line, already open there: ${shown}`, async ({
    page,
    weavie,
  }) => {
    const home = await activeSessionSlot(page);
    const { surface, slot: background } = await holdTurn(page, weavie.home);
    const worktree = sessionWorktrees(weavie.workspace)[0]!;
    await writeFile(join(worktree, "notes.txt"), "line\n".repeat(200));
    if (shown) {
      await openFile(page, "notes.txt");
      await expectRevealed(page, "notes.txt", 1);
      await openFile(page, "README.md");
    }
    await queueCommand(surface, "weavie.diff.against", { ref: "HEAD" });
    await queueCommand(surface, "weavie.review.open", { path: "notes.txt", line: 150 });

    await row(page, home).click();
    await expect(row(page, home)).toHaveClass(/\bactive\b/);
    await writeFile(join(worktree, "release-hold"), "");
    await expect
      .poll(() => persistedActiveTabs(weavie.home).some((path) => path.endsWith("notes.txt")))
      .toBe(true);

    await row(page, background).click();
    await expect(replies(surface)).toHaveCount(2);
    await expectRevealed(page, "notes.txt", 150);
  });
}

test("a review an agent opens on screen waits beside the palette, and comes up once it is closed", async ({
  page,
  weavie,
}) => {
  const { surface } = await holdTurn(page, weavie.home);
  const worktree = sessionWorktrees(weavie.workspace)[0]!;
  await openFile(page, "README.md");
  await writeFile(join(worktree, "notes.txt"), "one\nChanged for review\n");
  await queueCommand(surface, "weavie.diff.against", { ref: "HEAD" });
  await queueCommand(surface, "weavie.review.open", { path: "notes.txt", line: 2 });
  await openCommandPalette(page);
  await writeFile(join(worktree, "release-hold"), "");

  const review = page.locator(".editor-tab", { hasText: "Review Changes" });
  const file = page.locator(".editor-tab", { hasText: "notes.txt" });
  await expect(review).toBeVisible();
  await expect(file).toBeVisible();
  await expect(page.locator(".editor-tab.active")).toContainText("README.md");
  await expect(page.locator(".tb-omnibar-input")).toBeFocused();
  // The palette's Escape would interrupt a running turn.
  await expect(replies(surface)).toHaveCount(2);
  await page.keyboard.press("Escape");
  await file.click();
  await expectRevealed(page, "notes.txt", 2);

  // With the user where they were when it is asked for, the review comes up.
  await submitAcpDraft(surface, `mcp:runCommand:${JSON.stringify({ id: "weavie.review.open" })}`);
  await expect(page.locator(".editor-tab.active")).toContainText("Review Changes");
  await expect(page.locator(".unified-review-diffs")).toContainText("Changed for review");
});

// The host's answer is held until the user has changed tabs, so the diff is ready after they moved every run.
test.describe("while the diff computes", () => {
  let ready: PromiseWithResolvers<void>;
  let release: PromiseWithResolvers<void>;
  test.use({
    preNavigate: {
      async run(page) {
        ready = Promise.withResolvers<void>();
        release = Promise.withResolvers<void>();
        await page.routeWebSocket("**/*", (socket) => {
          socket.connectToServer().onMessage(async (data) => {
            const { feature, name } = JSON.parse(decodeTestWebSocketMessage(data));
            if (feature === "editor" && name === "openReview") {
              ready.resolve();
              await release.promise;
            }
            socket.send(data);
          });
        });
      },
    },
  });

  test("a tab the user goes to keeps the editor from the agent's review", async ({
    page,
    weavie,
  }) => {
    const surface = await createAcpSession(page, "feature/background-diff");
    await writeFile(
      join(sessionWorktrees(weavie.workspace)[0]!, "notes.txt"),
      "Changed for review\n",
    );
    await submitAcpDraft(surface, 'mcp:runCommand:{"id":"weavie.diff.againstHead"}');
    await ready.promise;
    await openFile(page, "README.md");
    release.resolve();

    await expect(page.locator(".editor-tab", { hasText: "Review Changes" })).toBeVisible();
    await expect(page.locator(".editor-tab.active")).toContainText("README.md");
  });
});
