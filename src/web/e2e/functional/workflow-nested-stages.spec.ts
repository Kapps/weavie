import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import { createAcpSession } from "../harness/acp-session";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { answerWorkflow, workflowTool, writeWorkflowSource } from "../harness/workflows";

// The harness calls tools through the composer and waits for each reply row, which folding a finished stage would hide.
// Tall enough that the virtualized transcript keeps every row of the run mounted.
test.use({ foldWorkflowStages: false, viewport: { width: 1280, height: 2400 } });

const GROUPS = `id: groups
description: Each group in its own conversation, each task forking its group.
stages:
  - id: list
    run: { prompt: List the groups }
    outputs: { groups: list }
  - id: group
    foreach: "{{list.groups}}"
    context: fresh
    outputs: { note: "{{task.note}}" }
    stages:
      - id: plan
        run: { prompt: "Plan {{group.item}}" }
      - id: task
        context: fork
        run: { prompt: "Build {{group.item}}" }
        outputs: { note: text }
        then:
          ask: "Ship {{task.note}}?"
          by: user
          choices: { ship: done, redo: task }
  - id: publish
    run: { prompt: "Publish {{group.note}}" }
`;

const complete = (outputs: unknown) =>
  `mcp:completeStage:${JSON.stringify({ outputs, summary: "Finished the stage" })}`;

test("a repeated group runs each entry in its own conversation and asks its questions in main", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "workflow-nested");
  const worktree = sessionWorktrees(weavie.workspace)[0]!;
  await writeWorkflowSource(worktree, "groups", GROUPS);
  // Nobody types into a stage's own conversation, so the fake agent answers each entry's plan and task.
  await writeFile(
    join(worktree, "respond-when"),
    JSON.stringify(
      ["auth", "billing"].flatMap((item) => [
        { contains: `Plan ${item}`, with: complete({}) },
        { contains: `Build ${item}`, with: complete({ note: `${item} built` }) },
      ]),
    ),
  );
  await workflowTool(surface, "runCommand", {
    id: "weavie.workflow.run",
    args: { workflow: "groups", inputs: {} },
  });
  const label = surface.locator(".pane-head .pane-run-label");
  const mainRows = surface.locator(".agent-transcript > .agent-virtual-row").filter({
    has: page.locator(".agent-entry-message.agent-tone-assistant"),
  });
  const row = (name: string) =>
    surface.locator(".agent-transcript .agent-rail-stage").filter({
      has: page.locator(".agent-rail-name", { hasText: new RegExp(`^${name}$`) }),
    });
  await workflowTool(surface, "completeStage", {
    outputs: { groups: ["auth", "billing"] },
    summary: "Listed the groups",
  });

  for (const [index, item] of ["auth", "billing"].entries()) {
    // Each entry is a row on the rail, its plan and task a step further in.
    await expect(row(`${index + 1} · ${item}`)).toHaveAttribute("data-visit-state", "running");
    await expect(label).toHaveText(`group ${index + 1}/2 · needs you`);
    await expect(row("task").last()).toHaveAttribute("data-visit-state", "asking");
    await expect(row("task").last()).toHaveCSS("--rail-depth", "2");
    await expect(
      mainRows.filter({ hasText: `Weavie now asks the user: Ship ${item} built?` }),
    ).toHaveCount(1);
    await expect(
      mainRows.filter({
        hasText: new RegExp(`inside .group. [(]entry ${index + 1} of 2: .${item}.[)]`),
      }),
    ).not.toHaveCount(0);
    await answerWorkflow(surface, "ship", "");
  }

  await expect(surface.locator(".agent-aside")).toHaveCount(0);
  await expect(mainRows.filter({ hasText: "Publish - auth: auth built" })).toHaveCount(1);
  await expect(mainRows.last()).toContainText("billing: billing built");
  await expect(label).toHaveText("publish");
});
