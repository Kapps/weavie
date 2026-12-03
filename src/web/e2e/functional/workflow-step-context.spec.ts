import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { runCommand } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { answerWorkflow, workflowTool, writeWorkflowSource } from "../harness/workflows";

test("a fresh workflow child keeps revisions and return visits while main receives its reports", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "workflow-child");
  await writeWorkflowSource(
    sessionWorktrees(weavie.workspace)[0]!,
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
  await workflowTool(surface, "runCommand", {
    id: "weavie.workflow.run",
    args: { workflow: "review-child", inputs: {} },
  });
  const child = surface.locator(".agent-aside");
  const mainRows = surface.locator(".agent-transcript > .agent-virtual-row").filter({
    has: page.locator(".agent-entry-message.agent-tone-assistant"),
    hasNot: page.locator(".agent-aside"),
  });
  await expect(child).toContainText("echo: Review cancellation");
  await expect(child.locator(".agent-card-head")).toContainText("review");
  const identity = await child.getAttribute("data-agent-aside");
  await submitAcpDraft(surface, "main remains usable");
  await expect(mainRows.filter({ hasText: "echo: main remains usable" })).toHaveCount(1);

  const complete = async () => {
    const reply = child.getByRole("textbox", { name: "Reply to review" });
    if (!(await reply.isVisible())) {
      await child.getByRole("button", { name: "Reply", exact: true }).click();
    }
    await reply.fill(
      `mcp:completeStage:${JSON.stringify({
        outputs: { note: "cancellation checked" },
        summary: "No blocking findings",
      })}`,
    );
    await reply.press("Enter");
  };
  const scrollToChild = async () => {
    await surface.locator(".agent-transcript-scroller").hover();
    await page.mouse.wheel(0, -10000);
  };
  const followMain = async () => {
    await surface.locator("[data-agent-composer] textarea").click();
    await runCommand(page, "Jump to Latest Agent Activity");
  };

  await complete();
  await followMain();
  await expect(mainRows.filter({ hasText: "Weavie now asks the user:" })).toContainText(
    "Accept cancellation checked?",
  );
  await expect(mainRows.filter({ hasText: "Summary: No blocking findings" })).toHaveCount(1);
  await answerWorkflow(surface, weavie.home, "revise", "Include shutdown");
  await scrollToChild();
  await expect(child).toHaveAttribute("data-agent-aside", identity!);
  await expect(child).toContainText("Include shutdown");
  await complete();
  await expect(surface.locator(".pane-head .pane-run")).toHaveAttribute(
    "title",
    /needs your answer/,
  );
  await followMain();
  await answerWorkflow(surface, weavie.home, "approve", "");
  await expect(
    mainRows.filter({ hasText: "echo: Publish after cancellation checked" }),
  ).toHaveCount(1);

  // Between visits the card stays open and answers a reply.
  await scrollToChild();
  const reply = child.getByRole("textbox", { name: "Reply to review" });
  if (!(await reply.isVisible()))
    await child.getByRole("button", { name: "Reply", exact: true }).click();
  await reply.fill("between visits");
  await reply.press("Enter");
  await expect(child).toContainText("echo: between visits");
  const publish = async (choice: string) => {
    await followMain();
    await workflowTool(surface, "completeStage", {
      outputs: {},
      summary: "Published after review",
    });
    await answerWorkflow(surface, weavie.home, choice, "");
  };

  // Returning to the stage continues the same conversation in the same card.
  await publish("again");
  await scrollToChild();
  await expect(child).toHaveCount(1);
  await expect(child).toHaveAttribute("data-agent-aside", identity!);
  await expect(child.getByText("echo: Review cancellation")).toHaveCount(2);
  await complete();
  await followMain();
  await expect(surface.locator(".pane-head .pane-run")).toHaveAttribute(
    "title",
    /needs your answer/,
  );
  await answerWorkflow(surface, weavie.home, "approve", "");
  await followMain();
  await expect(mainRows.last()).toContainText("echo: Publish after cancellation checked");
  await publish("finish");
  await expect(surface.locator(".pane-head .pane-run")).toBeHidden();
  await scrollToChild();
  await expect(child.getByRole("button", { name: "Reply", exact: true })).toHaveCount(0);
  await expect(child.getByRole("textbox")).toHaveCount(0);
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
  const working = surface.locator("[data-agent-composer] .agent-working");
  await expect(working.locator(".agent-working-label")).toHaveText("Working");
  await expect(working.getByRole("button", { name: "review" })).toBeVisible();
  await expect(surface.locator("[data-agent-composer] textarea")).toHaveAttribute(
    "placeholder",
    "Write a prompt — / for commands and skills",
  );
});
