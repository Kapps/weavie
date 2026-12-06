import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";

test.use({ progressDisplay: "folded" });

test("a folded turn keeps its answered question visible and opens to its subagents and tools", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "mixed-activity");
  await surface.locator(".pane-fullscreen").click();
  const workspace = sessionWorktrees(weavie.workspace)[0]!;
  await writeFile(join(workspace, "hold-activity-question"), "");
  await writeFile(join(workspace, "hold-activity-subagent"), "");
  await submitAcpDraft(surface, "activity-mixed");
  const turn = surface.locator(".agent-transcript .agent-turn-toggle");
  await expect(turn).toHaveAttribute("aria-expanded", "false");
  await expect(surface.locator(".agent-entry-activity")).toHaveCount(0);
  await expect(surface.locator(".agent-entry-message.agent-tone-assistant")).toHaveCount(0);

  await writeFile(join(workspace, "release-activity-question"), "");
  const question = surface.locator(".agent-entry-question");
  await expect(question).toHaveClass(/agent-entry-waiting/);
  await question.locator(".agent-choice-row").first().click();
  await turn.click();
  const child = surface.locator("[data-agent-subagent]");
  await expect(child).toHaveAttribute("data-state", "running");
  await expect(child).toContainText("Explore");
  await writeFile(join(workspace, "release-activity-subagent"), "");
  await expect(surface.locator(".agent-entry-result")).toHaveText(/Ready for review/);
  await expect(turn).toContainText("2 steps");
  await expect(turn).toContainText("1 subagent");
  await expect(turn).toHaveAttribute("aria-expanded", "true");
  await expect(question).not.toHaveClass(/agent-entry-waiting/);
  await expect(child).toHaveAttribute("data-state", "completed");
  await expect(surface.locator(".agent-tone-error")).toHaveCount(0);

  await turn.click();
  await expect(child).toHaveCount(0);
  await expect(surface.locator(".agent-entry-activity")).toHaveCount(0);
  await question.getByText("show prompt and options", { exact: true }).click();
  await expect(question.locator(".agent-input-choice.chosen")).toContainText(
    "Latest reasoning summary",
  );
  await expect(question).not.toHaveClass(/agent-entry-waiting/);
  await question.getByText("hide prompt", { exact: true }).click();
  await turn.click();
  await expect(child).toHaveAttribute("data-state", "completed");
  const trailing = surface.locator(".agent-entry-activity").last();
  await expect(trailing).not.toHaveClass(/agent-tone-error/);
  await trailing.locator("summary").click();
  const verification = trailing.locator(".agent-activity-step", {
    hasText: "Trailing verification",
  });
  await expect(verification.locator(".agent-step-status")).toHaveText("failed");
  await surface.locator(".pane-fullscreen").click();
  await child.getByRole("button", { name: "Explore", exact: true }).click();
  const tab = page.locator(".editor-agent-view");
  await expect(tab).toContainText("Reviewed the build output.");
  await tab.locator(".agent-updates-toggle").click();
  const tabActivity = tab.locator(".agent-entry-activity");
  await tabActivity.locator("summary").first().click();
  await expect(tabActivity.locator(".agent-activity-step")).toContainText("Read build output");
  await tabActivity.locator(".agent-tool-output-details > summary").click();
  await expect(tabActivity.locator(".agent-tool-output")).toContainText(
    "Build output: 12 checks passed.",
  );
  await expect(surface.locator(".agent-transcript [data-agent-subagent]")).toHaveCount(1);
});
