import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Locator, Page } from "@playwright/test";
import { createAcpSession, setFakeAcpMode, submitAcpDraft } from "../harness/acp-session";
import { activeSessionSlot, openFile, runCommand } from "../harness/actions";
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
  await writeFile(join(worktree, "notes.txt"), `${"line\n".repeat(150)}Changed for review\n`);
  await queueCommand(surface, "weavie.diff.against", { ref: "HEAD" });
  await queueCommand(surface, "weavie.review.open", { path: "notes.txt", line: 151 });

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
  await expect(replies(surface)).toHaveCount(2);
  await expect(
    page.locator(".unified-review-diffs").getByText("Changed for review"),
  ).toBeInViewport();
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
            if (feature === "editor" && name === "openOverlay") {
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
