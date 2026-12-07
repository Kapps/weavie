import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";

test.use({ progressDisplay: "folded" });

test("a turn's work folds into one line that names the running step and opens to its history", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "activity-progress");
  await surface.locator(".pane-fullscreen").click();
  const workspace = sessionWorktrees(weavie.workspace)[0]!;
  await writeFile(join(workspace, "hold-activity-progress"), "");
  await submitAcpDraft(surface, "activity-progress");
  const activities = surface.locator(".agent-entry-activity");
  const line = surface.locator(".agent-updates-toggle");
  const update = surface.locator(".agent-entry-message", { hasText: "Update 2:" });
  await expect(line).toContainText("Working · 7 steps · 7 updates");
  await expect(line).toContainText("running search: Verify application");
  await expect(line).toHaveAttribute("aria-expanded", "false");
  await expect(update).toHaveCount(0);
  await expect(activities).toHaveCount(0);
  await expect(surface.locator(".agent-entry-message.agent-tone-assistant")).toHaveCount(0);

  await line.press("Enter");
  await expect(line).toHaveAttribute("aria-expanded", "true");
  // Opened, each run of work sits under the update that announced it.
  await expect(activities).toHaveCount(7);
  await expect(activities.first().locator("summary").first()).toHaveText("searched 1 time");
  for (let index = 1; index <= 6; index++) {
    await expect(
      surface.locator(".agent-entry-message", { hasText: `Update ${index}:` }),
    ).toBeInViewport();
  }
  await line.click();
  await expect(update).toHaveCount(0);

  await surface.locator(".pane-fullscreen").click();
  const narrow = await line.locator(".agent-thought-preview").evaluate((element) => ({
    width: element.clientWidth,
    content: element.scrollWidth,
    overflow: getComputedStyle(element).textOverflow,
  }));
  expect(narrow.content).toBeGreaterThan(narrow.width);
  expect(narrow.overflow).toBe("ellipsis");
  const counts = await line.locator(".agent-turn-summary").evaluate((element) => ({
    height: element.getBoundingClientRect().height,
    line: Number.parseFloat(getComputedStyle(element).lineHeight),
    width: element.clientWidth,
    content: element.scrollWidth,
  }));
  expect(counts.height).toBeLessThan(counts.line * 1.5);
  expect(counts.content).toBe(counts.width);
  await surface.locator(".pane-fullscreen").click();

  await writeFile(join(workspace, "release-activity-progress"), "");
  await expect(surface.locator(".agent-entry-result")).toContainText(
    "The verification needs attention",
  );
  await expect(line).toHaveText("Worked · 7 steps · 7 updates");
  await expect(activities).toHaveCount(0);
  const settled = activities.last();
  const failed = settled.locator(".agent-activity-step", { hasText: "Verify application" });
  await line.click();
  await expect(settled).not.toHaveClass(/agent-tone-error/);
  await expect(settled.locator("summary").first()).toHaveText("searched 1 time");
  await settled.locator("summary").first().focus();
  await page.keyboard.press("Enter");
  await expect(failed.locator(".agent-step-status")).toHaveText("failed");
  await failed.locator(".agent-tool-output-details > summary").press("Enter");
  await expect(failed.locator(".agent-tool-output")).toContainText(
    "Verification output: one assertion needs attention.",
  );

  await page.reload();
  await surface.locator(".pane-fullscreen").click();
  await expect(line).toHaveAttribute("aria-expanded", "false");
  await expect(update).toHaveCount(0);
  await line.click();
  await settled.locator("summary").first().click();
  await failed.locator(".agent-tool-output-details > summary").click();
  await expect(failed.locator(".agent-tool-output")).toContainText(
    "Verification output: one assertion needs attention.",
  );
  await line.click();

  await submitAcpDraft(surface, 'mcp:setSetting:{"key":"agent.progressDisplay","value":"all"}');
  await expect(surface.locator(".agent-entry-result").last()).toContainText("setSetting:");
  await expect(line).toHaveCount(0);
  await surface.locator(".agent-body").press("Home");
  await expect(update).toBeInViewport();
  await submitAcpDraft(surface, 'mcp:setSetting:{"key":"agent.progressDisplay","value":"folded"}');
  await expect(line.first()).toHaveAttribute("aria-expanded", "false");
  await expect(update).toHaveCount(0);
});

test("replies the agent stopped on stay visible while the rest of the turn folds into its one line", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "reply-stops");
  const workspace = sessionWorktrees(weavie.workspace)[0]!;
  await writeFile(join(workspace, "hold-replies-wake"), "");
  await submitAcpDraft(surface, "replies-claude");
  const line = surface.locator(".agent-updates-toggle");
  const replies = surface.locator(".agent-entry-message.agent-tone-assistant .agent-markdown");
  const answer = "Nothing is overridden, and the checks are running.";
  await expect(replies).toHaveText([answer]);
  await expect(line).toContainText("1 step · 1 update");

  // The agent is woken inside the open turn, then stops three more times.
  await writeFile(join(workspace, "release-replies-wake"), "");
  const stops = [
    answer,
    "The review is clean.",
    "Publishing the change.",
    "Everything is published.",
  ];
  await expect(replies).toHaveText(stops);
  await expect(line).toHaveText("Worked · 4 steps · 2 updates");

  // A background job wakes it after the turn completed.
  await writeFile(join(workspace, "release-replies-late"), "");
  const shown = [...stops, "The late job finished."];
  await expect(replies).toHaveText(shown);
  await expect(line).toHaveText("Worked · 5 steps · 2 updates");

  await page.reload();
  await expect(replies).toHaveText(shown);
  await expect(line).toHaveText("Worked · 5 steps · 2 updates");
  await line.click();
  await expect(replies.filter({ hasText: "Checks pass; reading the review next." })).toBeVisible();
});

test("a reply a blocked stop sent the agent on from stays visible", async ({ page }) => {
  const surface = await createAcpSession(page, "blocked-stop");
  await submitAcpDraft(surface, "replies-blocked-stop");
  await expect(
    surface.locator(".agent-entry-message.agent-tone-assistant .agent-markdown"),
  ).toHaveText(["It printed hi.", "It is sunny."]);
  await expect(surface.locator(".agent-updates-toggle")).toHaveText(
    "Worked · 1 step · 1 thought · 1 update",
  );
});

for (const side of [false, true]) {
  test(`opening a long work line in ${side ? "BTW" : "main"} keeps the line and its first text in view`, async ({
    page,
    weavie,
  }) => {
    const surface = await createAcpSession(page, "long-activity-progress");
    await surface.locator(".pane-fullscreen").click();
    const workspace = sessionWorktrees(weavie.workspace)[0]!;
    await writeFile(join(workspace, "hold-activity-progress"), "");
    await submitAcpDraft(surface, `${side ? "/btw " : ""}activity-progress-long`);
    const conversation = side ? surface.locator(".agent-aside") : surface;
    const line = conversation.locator(".agent-updates-toggle");
    await expect(line).toContainText("Working · 25 steps · 25 updates");
    await expect(line).toBeInViewport();
    await line.click();
    await expect(line).toHaveAttribute("aria-expanded", "true");
    await expect(line).toBeInViewport();
    await expect(
      conversation.locator(".agent-entry-message", { hasText: "Update 1:" }),
    ).toBeInViewport();
    await line.click();
    await expect(line).toHaveAttribute("aria-expanded", "false");
    await expect(line).toBeInViewport();
    await expect(line).toContainText("running search: Verify application");
    await writeFile(join(workspace, "release-activity-progress"), "");
  });
}
