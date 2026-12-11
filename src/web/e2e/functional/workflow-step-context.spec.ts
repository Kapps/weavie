import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { answerWorkflow, workflowTool, writeWorkflowSource } from "../harness/workflows";

// The harness calls tools through the composer and waits for each reply row, which folding a finished stage would hide.
// Tall enough that the virtualized transcript keeps every row of the run mounted.
test.use({ foldWorkflowStages: false, viewport: { width: 1280, height: 2400 } });

test("a fresh stage keeps its revisions and return visits in its own conversation, drawn on the rail", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "workflow-child");
  const worktree = sessionWorktrees(weavie.workspace)[0]!;
  await writeWorkflowSource(
    worktree,
    "review-child",
    `id: review-child
description: Review in a separate conversation.
stages:
  - id: review
    context: fresh
    run: { prompt: Review cancellation }
    outputs: { note: text }
    then:
      ask: "Accept {{review.note}}?"
      by: user
      choices: { revise: review, approve: publish }
  - id: publish
    run: { prompt: "Publish after {{review.note}}" }
    then:
      ask: "Review again?"
      by: user
      choices: { again: review, finish: done }
`,
  );
  const complete = `mcp:completeStage:${JSON.stringify({
    outputs: { note: "cancellation checked" },
    summary: "No blocking findings",
  })}`;
  // Nobody types into a stage's own conversation, so the fake agent answers its first visit, revision and return.
  await writeFile(
    join(worktree, "respond-when"),
    JSON.stringify([
      { contains: "Review cancellation", with: complete },
      { contains: "Revise the work accordingly", with: complete },
      { contains: "Review cancellation", with: complete },
    ]),
  );
  await workflowTool(surface, "runCommand", {
    id: "weavie.workflow.run",
    args: { workflow: "review-child", inputs: {} },
  });
  const mainRows = surface.locator(".agent-transcript > .agent-virtual-row").filter({
    has: page.locator(".agent-entry-message.agent-tone-assistant"),
  });
  const review = surface.locator(".agent-transcript .agent-rail-stage").filter({
    has: page.locator(".agent-rail-name", { hasText: /^review$/ }),
  });
  const completed = surface.locator(".agent-virtual-row", {
    hasText: "completeStage: Complete. The main conversation receives the result",
  });
  const run = surface.locator(".pane-head .pane-run");

  // Its conversation's rows follow its row on the rail; no card is drawn for it.
  await expect(completed).toHaveCount(1);
  await expect(surface.locator(".agent-aside")).toHaveCount(0);
  await expect(mainRows.filter({ hasText: "Weavie now asks the user:" })).toContainText(
    "Accept cancellation checked?",
  );
  await submitAcpDraft(surface, "main remains usable");
  await expect(mainRows.filter({ hasText: "echo: main remains usable" })).toHaveCount(1);

  // A revision continues the same visit in the same conversation.
  await answerWorkflow(surface, "revise", "Include shutdown");
  await expect(completed).toHaveCount(2);
  await expect(review).toHaveCount(1);
  await expect(run).toHaveAttribute("title", /needs your answer/);
  await answerWorkflow(surface, "approve", "");
  await expect(
    mainRows.filter({ hasText: "echo: Publish after cancellation checked" }),
  ).toHaveCount(1);
  const publish = async (choice: string) => {
    await workflowTool(surface, "completeStage", {
      outputs: {},
      summary: "Published after review",
    });
    await answerWorkflow(surface, choice, "");
  };

  // Returning to the stage is its second pass, its rows under its own row.
  await publish("again");
  const second = review.filter({ has: page.locator(".agent-rail-mark", { hasText: "2nd pass" }) });
  await expect(second).toHaveCount(1);
  // Flake 2026-12-06 23:23 UTC, https://github.com/Kapps/weavie/actions/runs/47714266313 — the index was read while the
  // 2nd pass row was still the latest (0). Fix: read it only once the visit's question to the user has landed.
  await expect(mainRows.last()).toContainText("Accept cancellation checked?");
  // The row right below it is the same conversation's reply to this visit; the pane counts rows up from the latest.
  // Flake 2026-12-10 01:40 UTC, https://github.com/Kapps/weavie/actions/runs/48448104426 — a row landed between
  // reading the 2nd pass row's index and looking up the one below it. Fix: read both from one snapshot of the rows.
  await expect
    .poll(() =>
      surface.locator(".agent-virtual-row").evaluateAll((rows) => {
        const index = (row: Element) => Number(row.getAttribute("data-index"));
        const pass = rows.find((row) =>
          [...row.querySelectorAll(".agent-rail-mark")].some((mark) =>
            mark.textContent?.includes("2nd pass"),
          ),
        );
        const below = pass && rows.find((row) => index(row) === index(pass) - 1);
        return below?.textContent ?? "";
      }),
    )
    .toContain("completeStage: Complete. The main conversation receives the result");
  await expect(run).toHaveAttribute("title", /needs your answer/);
  await answerWorkflow(surface, "approve", "");
  await expect(mainRows.last()).toContainText("echo: Publish after cancellation checked");
  await publish("finish");
  await expect(run.locator(".pane-run-label")).toHaveText("done");
});

test("the working line names a step that works in its card after main's turn ends", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "workflow-working-line");
  await writeWorkflowSource(
    sessionWorktrees(weavie.workspace)[0]!,
    "held-review",
    `id: held-review
description: Review in a separate conversation.
stages:
  - id: review
    context: fresh
    run: { prompt: hold }
`,
  );
  await workflowTool(surface, "runCommand", {
    id: "weavie.workflow.run",
    args: { workflow: "held-review", inputs: {} },
  });
  const working = surface.locator("[data-agent-turn-work] .agent-working");
  await expect(working.locator(".agent-working-label")).toHaveText("Working");
  await expect(working.getByRole("button", { name: "review" })).toBeVisible();
  await expect(surface.locator("[data-agent-composer] textarea")).toHaveAttribute(
    "placeholder",
    "Write a prompt — / for commands and skills",
  );
});
