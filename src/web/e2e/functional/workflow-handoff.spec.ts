import { createAcpSession } from "../harness/acp-session";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { workflowTool, writeWorkflowSource } from "../harness/workflows";

const PR = "https://github.com/acme/app/pull/7";
const completes = (outputs: object, summary: string) =>
  `'mcp:completeStage:${JSON.stringify({ outputs, summary })}'`;

// The first stage completes itself, so the handoff happens with no turn of the harness in between.
const TASK = `id: task
description: Draft a pull request, then hand it to the watcher.
summary: false
stages:
  - id: draft
    run: { prompt: ${completes({ pr: PR }, "Opened the draft.")} }
    outputs: { pr: pr }
  - id: watch
    workflow: watcher
    args: { pr: "{{draft.pr}}" }
`;

const WATCHER = `id: watcher
description: Watch a pull request.
inputs: { pr: pr }
stages:
  - id: checks
    run: { prompt: "watch {{inputs.pr}}" }
`;

test("a handoff ends the run on its handoff row and the next run takes the rail and the header", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "workflow-handoff");
  const worktree = sessionWorktrees(weavie.workspace)[0]!;
  await writeWorkflowSource(worktree, "task", TASK);
  await writeWorkflowSource(worktree, "watcher", WATCHER);
  await workflowTool(surface, "runCommand", {
    id: "weavie.workflow.run",
    args: { workflow: "task", inputs: {} },
  });

  await expect(surface.getByText(`echo: watch ${PR}`)).toBeVisible();
  const titles = surface.locator(".agent-rail-title");
  await expect(titles.locator(".agent-rail-name")).toHaveText(["task", "watcher"]);
  await expect(titles.locator(".agent-rail-outcome")).toHaveText(["finished", "running"]);
  const handoff = surface.locator(".agent-rail-stage").filter({
    has: page.locator(".agent-rail-name", { hasText: /^watch$/ }),
  });
  await expect(handoff).toHaveAttribute("data-visit-state", "done");
  await expect(handoff.locator(".agent-rail-outcome")).toHaveText("handed off to watcher");
  // The new run's turn is its stage's row, never a prompt of its own.
  await expect(
    surface.locator(".agent-entry-message.agent-tone-user", { hasText: /watch/ }),
  ).toHaveCount(0);

  const header = surface.locator(".pane-head .pane-run");
  await expect(header).toHaveAttribute("title", /^watcher · checks · /);
  await expect(header.locator(".pane-run-block")).toHaveCount(1);
});
