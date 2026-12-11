import { createAcpSession } from "../harness/acp-session";
import { expect, test } from "../harness/fixtures";
import { workflowTool } from "../harness/workflows";

test("a failing script wakes the agent with one turn headed by its name, and its row shows the failure", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "script-wake");
  const prompts = surface.locator(".agent-entry-message.agent-tone-user");
  const before = await prompts.count();
  await workflowTool(surface, "armScript", {
    name: "deploy-check",
    description: "Checks the deploy once",
    script: "echo deploy check failed && exit 3",
    interval: "once",
    timeLimitSeconds: 30,
  });

  const wake = prompts.filter({
    has: page.locator(".agent-entry-label", { hasText: /^Script: deploy-check$/ }),
  });
  await expect(wake).toHaveCount(1);
  await expect(wake).toContainText("Script 'deploy-check' failed: exit 3");
  await expect(wake).toContainText("deploy check failed");
  await expect(surface.locator(".agent-entry-message.agent-tone-assistant").last()).toContainText(
    "echo: [deploy-check]",
  );
  await expect(prompts).toHaveCount(before + 2);

  await surface.getByRole("button", { name: "Expand Background Work", exact: true }).click();
  const row = surface.locator("[data-agent-background-work] [data-script]");
  await expect(row).toHaveAttribute("data-state", "failed");
  await expect(row).toContainText("once");
  await row.locator(".agent-subagent-select").click();
  const view = page.locator('.editor-agent-view [data-agent-script][data-state="failed"]');
  await expect(view.locator(".agent-task-facts").first()).toContainText("exit 3");
  await expect(view.locator('[data-script-run="failed"]').getByRole("cell").nth(1)).toHaveText("3");
  await expect(view.locator('[data-script-run="failed"]')).toContainText("deploy check failed");
});

test("a live script lists its session as background work until it stops", async ({ page }) => {
  const surface = await createAcpSession(page, "script-watching");
  const chip = page.locator(".session-chip.active");
  await expect(chip).toHaveClass(/status-idle/);
  await workflowTool(surface, "armScript", {
    name: "pr-watch",
    description: "Watches the pull request",
    script: "exit 0",
    interval: 3600,
    timeLimitSeconds: 30,
  });
  await expect(chip).toHaveClass(/status-watching/);
  await expect(chip).toHaveAttribute("title", /background work/i);

  await surface.getByRole("button", { name: "Expand Background Work", exact: true }).click();
  await surface
    .locator("[data-agent-background-work] [data-script]")
    .getByRole("button", { name: /^Stop / })
    .click();
  await expect(chip).toHaveClass(/status-idle/);
});
