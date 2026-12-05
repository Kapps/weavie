import type { Page } from "@playwright/test";
import { createAcpSession } from "../harness/acp-session";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { answerWorkflow, workflowTool, writeWorkflowSource } from "../harness/workflows";

// The harness calls tools through the composer and waits for each reply row, which folding a finished stage would hide.
// Tall enough that the virtualized transcript keeps the whole short rail mounted.
test.use({ foldWorkflowStages: false, viewport: { width: 1280, height: 2000 } });

const RAIL = `id: rail
description: A change, a polish the user may skip, and a ship.
stages:
  - id: change
    run: { prompt: Change it }
    outputs: { kind: text }
  - id: polish
    if: { ask: "Polish it?", by: user }
    run: { prompt: Polish it }
  - id: ship
    run: { prompt: Ship it }
`;

test("a run's rail shows its title and each stage with what it came to", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "workflow-rail");
  await writeWorkflowSource(sessionWorktrees(weavie.workspace)[0]!, "rail", RAIL);
  await workflowTool(surface, "runCommand", {
    id: "weavie.workflow.run",
    args: { workflow: "rail", inputs: {} },
  });
  const stage = (page: Page, name: string) =>
    surface.locator(".agent-rail-stage").filter({
      has: page.locator(".agent-rail-name", { hasText: new RegExp(`^${name}$`) }),
    });

  await expect(surface.locator(".agent-rail-title .agent-rail-name")).toHaveText("rail");
  await expect(surface.locator(".agent-rail-title .agent-rail-outcome")).toHaveText("running");
  await expect(stage(page, "change")).toHaveAttribute("data-rail-state", "live");
  await expect(stage(page, "change").locator(".agent-rail-outcome")).toHaveText("working");
  // The run's own turn is its stage's row, never a prompt.
  await expect(
    surface.locator(".agent-entry-message.agent-tone-user", { hasText: /^Change it$/ }),
  ).toHaveCount(0);
  await expect(surface.getByText("echo: Change it")).toBeVisible();

  await workflowTool(surface, "completeStage", {
    outputs: { kind: "bug" },
    summary: "Changed the thing.\nIn detail.",
  });
  await answerWorkflow(surface, weavie.home, "no", "");

  await expect(stage(page, "ship")).toHaveAttribute("data-rail-state", "live");
  await expect(stage(page, "change")).toHaveAttribute("data-visit-state", "done");
  await expect(stage(page, "change").locator(".agent-rail-outcome")).toHaveText(
    "Changed the thing.",
  );
  // The completeStage call above went through the composer, so the change stage heard from the user.
  await expect(stage(page, "change").locator(".agent-rail-mark")).toHaveText(["1 from you"]);
  await expect(stage(page, "polish")).toHaveAttribute("data-visit-state", "skipped");
  await expect(stage(page, "polish").locator(".agent-rail-outcome")).toHaveText("skipped");
  await expect(stage(page, "polish").locator(".agent-rail-time")).toHaveCount(0);
  await expect(surface.locator(".agent-rail-row .agent-rail-name")).toHaveText([
    "rail",
    "change",
    "polish",
    "ship",
  ]);

  await workflowTool(surface, "failStage", { reason: "no access to the registry" });
  await expect(stage(page, "ship")).toHaveAttribute("data-visit-state", "paused");
  await expect(stage(page, "ship").locator(".agent-rail-outcome")).toContainText(
    "no access to the registry",
  );
  await expect(surface.locator(".agent-rail-title .agent-rail-outcome")).toHaveText("paused");
});
