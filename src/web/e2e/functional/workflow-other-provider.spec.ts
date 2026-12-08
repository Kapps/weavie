import { readFile, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { createAcpSession } from "../harness/acp-session";
import { test as base, expect } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { fakeAcpProgram } from "../harness/test-programs";
import { answerWorkflow, workflowTool, writeWorkflowSource } from "../harness/workflows";

// A second installed agent for a stage to run on, beside the session's own.
const test = base.extend({
  workspaceSeed: {
    async run(_workspace, { home }) {
      const path = join(home, ".weavie", "acp", "custom.json");
      const registry = JSON.parse(await readFile(path, "utf8"));
      registry.agents.push({
        id: "reviewer-acp",
        name: "Reviewer ACP",
        command: fakeAcpProgram.command,
        args: [...fakeAcpProgram.args],
        env: {},
      });
      await writeFile(path, JSON.stringify(registry));
    },
  },
});

test.use({ foldWorkflowStages: false });

test("a fresh stage on another provider runs with no card and is named on the run line", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "other-provider");
  const worktree = sessionWorktrees(weavie.workspace)[0]!;
  const complete = `mcp:completeStage:${JSON.stringify({
    outputs: { note: "cancellation checked" },
    summary: "No blocking findings",
  })}`;
  await writeWorkflowSource(
    worktree,
    "reviewed-elsewhere",
    `id: reviewed-elsewhere
description: Review on another provider's agent.
agents:
  reviewer: { provider: reviewer-acp, model: beta }
stages:
  - id: review
    agent: reviewer
    context: fresh
    run: { prompt: '${complete}' }
    outputs: { note: text }
    then:
      ask: "Accept {{review.note}}?"
      by: user
      choices: { approve: done, revise: review }
`,
  );
  await workflowTool(surface, "runCommand", {
    id: "weavie.workflow.run",
    args: { workflow: "reviewed-elsewhere", inputs: {} },
  });
  const run = surface.locator(".pane-head .pane-run");
  const mainRows = surface.locator(".agent-transcript > .agent-virtual-row").filter({
    has: page.locator(".agent-entry-message.agent-tone-assistant"),
  });

  // The stage's result reaches main though nothing of the stage's own conversation was drawn.
  await expect(mainRows.filter({ hasText: "Weavie now asks the user:" })).toContainText(
    "Accept cancellation checked?",
  );
  await expect(run).toHaveAttribute(
    "title",
    /review on reviewer \(reviewer-acp beta\) · needs your answer/,
  );
  await expect(surface.locator(".agent-aside")).toHaveCount(0);
  await expect(
    surface.locator(".agent-virtual-row", { hasText: "completeStage: Complete." }),
  ).toHaveCount(0);

  await answerWorkflow(surface, "approve", "");
  await expect(run.locator(".pane-run-label")).toHaveText("done");
});
