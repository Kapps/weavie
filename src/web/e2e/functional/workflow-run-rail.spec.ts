import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Locator, Page } from "@playwright/test";
import { createAcpSession, expectHeaderOnlyCard, submitAcpDraft } from "../harness/acp-session";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { answerWorkflow, workflowTool, writeWorkflowSource } from "../harness/workflows";

// Tall enough that the virtualized transcript keeps the whole short rail mounted.
test.use({ viewport: { width: 1280, height: 2400 } });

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

const stageOf = (page: Page, surface: Locator, name: string) =>
  surface.locator(".agent-transcript .agent-rail-stage").filter({
    has: page.locator(".agent-rail-name", { hasText: new RegExp(`^${name}$`) }),
  });

test.describe("with folding off", () => {
  // The harness calls tools through the composer and waits for each reply row, which folding a finished stage would hide.
  test.use({ foldWorkflowStages: false });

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
    const stage = (page: Page, name: string) => stageOf(page, surface, name);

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
    await answerWorkflow(surface, "no", "");

    await expect(stage(page, "ship")).toHaveAttribute("data-rail-state", "live");
    await expect(stage(page, "change")).toHaveAttribute("data-visit-state", "done");
    await expect(stage(page, "change").locator(".agent-rail-outcome")).toHaveText(
      "Changed the thing.",
    );
    // The completeStage call above went through the composer, so the change stage heard from the user.
    await expect(stage(page, "change").locator(".agent-rail-mark")).toHaveText(["1 from you"]);
    await expect(stage(page, "polish")).toHaveAttribute("data-visit-state", "skipped");
    await expect(stage(page, "polish").locator(".agent-rail-outcome")).toHaveText(
      "skipped · you answered no",
    );
    await expect(
      stage(page, "polish").getByRole("button", { name: "Usage for polish" }),
    ).toHaveText("Usage");
    // With nothing folded, each finished stage heads a frame around the rows it shows.
    await expect(stage(page, "change")).toHaveAttribute("data-rail-box", "past");
    await expect(stage(page, "ship")).toHaveAttribute("data-rail-box", "live");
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

  test("a group is a label over its steps, the first of them its decision", async ({
    page,
    weavie,
  }) => {
    const surface = await createAcpSession(page, "workflow-decision");
    await writeWorkflowSource(
      sessionWorktrees(weavie.workspace)[0]!,
      "gated",
      `id: gated
description: A group the user lets in, holding one stage.
stages:
  - id: checked
    if: { ask: "Check it?", by: user }
    stages:
      - id: check
        run: { prompt: Check it }
`,
    );
    await workflowTool(surface, "runCommand", {
      id: "weavie.workflow.run",
      args: { workflow: "gated", inputs: {} },
    });
    const group = stageOf(page, surface, "checked");
    const decision = stageOf(page, surface, "decision");
    // Waiting on the answer, the decision is an open step that says so.
    await expect(group).toHaveClass(/agent-rail-label/);
    await expect(decision).toHaveAttribute("data-rail-box", "past");
    await expect(decision.locator(".agent-rail-outcome")).toHaveText("needs you");
    await answerWorkflow(surface, "yes", "");

    // Answered, it is a finished step that says who answered, and the stage it let in is the working one.
    await expect(stageOf(page, surface, "check")).toHaveAttribute("data-rail-box", "live");
    await expect(group).not.toHaveAttribute("data-rail-box");
    await expect(decision).toHaveAttribute("data-rail-box", "past");
    await expect(decision.locator(".agent-rail-outcome")).toHaveText("you answered yes");
    await expect(decision).toHaveCSS("--rail-depth", "1");
    await expect(
      surface.locator(".agent-virtual-row", { hasText: "Check it?" }).first(),
    ).toHaveClass(/agent-row-rail-past/);
  });

  test("a long task name in a paused stage's head is cut to one line short of its duration", async ({
    page,
    weavie,
  }) => {
    const surface = await createAcpSession(page, "workflow-long-task");
    const item =
      "Starting on Fable: make the composer's field list the provider's models as well as the saved roles, and let a session start on a bare model";
    const done = (outputs: unknown) =>
      JSON.stringify(`mcp:completeStage:${JSON.stringify({ outputs, summary: "Done" })}`);
    await writeWorkflowSource(
      sessionWorktrees(weavie.workspace)[0]!,
      "long",
      `id: long
description: One task with a long item.
stages:
  - id: list
    run: { prompt: ${done({ items: [item] })} }
    outputs: { items: list }
  - id: propose
    foreach: "{{list.items}}"
    run: { prompt: Propose it }
`,
    );
    await workflowTool(surface, "runCommand", {
      id: "weavie.workflow.run",
      args: { workflow: "long", inputs: {} },
    });
    const stage = stageOf(page, surface, `1 · ${item}`);
    await expect(stage).toHaveAttribute("data-rail-box", "live");
    await workflowTool(surface, "failStage", { reason: "no access to the registry" });
    await expect(stage).toHaveAttribute("data-visit-state", "paused");
    await expect(stage.locator(".agent-rail-outcome")).toContainText("no access to the registry");
    const name = stage.locator(".agent-rail-name");
    const right = (box: { x: number; width: number } | null) => box!.x + box!.width;

    expect((await stage.locator(".agent-rail-box-top").boundingBox())!.height).toBe(
      (await name.boundingBox())!.height,
    );

    expect(right(await name.boundingBox())).toBeLessThanOrEqual(
      (await stage.locator(".agent-stage-duration").boundingBox())!.x,
    );
    expect(right(await stage.boundingBox())).toBeLessThanOrEqual(
      right(await surface.locator(".agent-transcript").boundingBox()),
    );
    expect(await name.evaluate((node) => node.scrollWidth > node.clientWidth)).toBe(true);
    await expect(name).toHaveAttribute("title", `1 · ${item}`);
  });
});

// The first stage completes itself, so no composer call of the harness lands in a stage that folds.
const folding = (summary: string) => `id: folding
description: A stage that completes itself, then one that keeps working.
stages:
  - id: draft
    run: { prompt: 'mcp:completeStage:{"outputs":{},"summary":${JSON.stringify(summary)}}' }
  - id: ship
    run: { prompt: Ship it }
`;

const rowOf = (stage: Locator) =>
  stage.locator("xpath=ancestor::div[contains(@class,'agent-virtual-row')]");

test("a finished stage folds to its row once the next starts, and opens framed where it was clicked", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "workflow-fold");
  const outcomeText = "Traced the model warning to four saved sessions.";
  const summary = `${outcomeText} Each time a session resumed, it replayed a stored warning even when the selected model already matched.\nThe final session resumed without replaying the warning.`;
  await writeWorkflowSource(sessionWorktrees(weavie.workspace)[0]!, "folding", folding(summary));
  await workflowTool(surface, "runCommand", {
    id: "weavie.workflow.run",
    args: { workflow: "folding", inputs: {} },
  });
  const draft = stageOf(page, surface, "draft");
  const ship = stageOf(page, surface, "ship");
  const draftReply = surface.locator(".agent-virtual-row", { hasText: "completeStage: Complete." });

  await expect(ship).toHaveAttribute("data-rail-box", "live");
  await expect(rowOf(ship)).toHaveClass(/agent-row-rail-live/);
  await expect(draft).toHaveAttribute("data-rail-state", "folded");
  await expect(draftReply).toHaveCount(0);
  // Flake 2026-12-06 23:48 UTC, https://github.com/Kapps/weavie/actions/runs/47717391690 — top was read before ship's
  // reply landed; that reply then took the Results header from the runCommand row above, moving draft up 36px. Fix:
  // measure once ship's reply is in.
  await expect(surface.getByText("echo: Ship it")).toBeVisible();

  // Folded, the row is the summary's first sentence on one line.
  const outcome = draft.locator(".agent-rail-outcome");
  await expect(outcome).toHaveText(outcomeText);

  const top = (await draft.boundingBox())!.y;
  await draft.locator("button[aria-expanded]").click();
  await expect(draft).toHaveAttribute("data-rail-state", "opened");
  await expect(draft).toHaveAttribute("data-rail-box", "past");
  await expect(draftReply).toHaveClass(/agent-row-rail-past/);
  await expect(outcome).toHaveText(outcomeText);
  expect(Math.abs((await draft.boundingBox())!.y - top)).toBeLessThan(2);

  // The rest of the summary is behind its own line.
  await expect(draft).not.toContainText("The final session resumed");
  await draft.locator("summary", { hasText: "Summary" }).click();
  await expect(draft).toContainText("The final session resumed without replaying the warning.");
  expect(Math.abs((await draft.boundingBox())!.y - top)).toBeLessThan(2);

  await draft.locator("button[aria-expanded]").click();
  await expect(draft).toHaveAttribute("data-rail-state", "folded");
  await expect(draftReply).toHaveCount(0);
  await page.setViewportSize({ width: 780, height: 1600 });
  const name = draft.locator(".agent-rail-name");
  await expect
    .poll(async () => (await outcome.boundingBox())!.y - (await name.boundingBox())!.y)
    .toBeGreaterThan(0);
  expect((await outcome.boundingBox())!.x).toBe((await name.boundingBox())!.x);
});

for (const context of ["continue", "fresh"])
  test(`a group's question closes its last ${context} step and is headed by the findings pinned there`, async ({
    page,
    weavie,
  }) => {
    const surface = await createAcpSession(page, "workflow-group-question");
    await writeWorkflowSource(
      sessionWorktrees(weavie.workspace)[0]!,
      "proposing",
      `id: proposing
description: A proposal the user approves, then a ship.
stages:
  - id: proposals
    stages:
      - id: propose
        context: ${context}
        run: { prompt: complete-stage-with-finding }
    then: { ask: "Approve it?", by: user, choices: { approve: ship, revise: proposals } }
  - id: ship
    run: { prompt: Ship it }
`,
    );
    await submitAcpDraft(
      surface,
      'mcp:runCommand:{"id":"weavie.workflow.run","args":{"workflow":"proposing","inputs":{}}}',
    );
    const propose = stageOf(page, surface, "propose");
    const decision = stageOf(page, surface, "decision");
    const finding = surface.locator(".agent-virtual-row", {
      hasText: "The saved warning replays.",
    });
    const question = surface.locator(".agent-virtual-row", { hasText: "Approve it?" });
    const order = async (...rows: Locator[]) => {
      const tops = await Promise.all(rows.map(async (row) => (await row.boundingBox())!.y));
      expect(tops).toEqual([...tops].sort((a, b) => a - b));
    };
    const asked = async () => {
      await expect(propose).toHaveAttribute("data-rail-state", "folded");
      await expect(decision.locator(".agent-rail-outcome")).toHaveText("needs you");
      for (const row of [rowOf(decision), finding, question])
        await expect(row).toHaveClass(/agent-row-rail-past/);
      await order(propose, decision, finding, question);
    };
    await asked();

    await propose.locator("button[aria-expanded]").click();
    await expect(propose).toHaveAttribute("data-rail-state", "opened");
    await expect(finding).toHaveCount(1);
    await order(propose, finding, decision, question);
    await propose.locator("button[aria-expanded]").click();
    await asked();

    await page.reload();
    await asked();

    await submitAcpDraft(surface, 'answer-workflow:{"choice":"approve","feedback":""}');
    await expect(stageOf(page, surface, "ship")).toHaveAttribute("data-rail-state", "live");
    await expect(stageOf(page, surface, "proposals")).toHaveAttribute("data-rail-state", "folded");
    await expect(question).toHaveCount(0);
    await stageOf(page, surface, "proposals").locator("button[aria-expanded]").click();
    await expect(decision).toHaveAttribute("data-rail-state", "folded");
    await expect(decision.locator(".agent-rail-outcome")).toHaveText("you answered approve");
    await expect(decision.locator(".agent-rail-mark")).toHaveText(["1 from you"]);
  });

const lines = (count: number) =>
  Array.from({ length: count }, (_, index) => `Draft line ${index}.`).join("\\n\\n");

test.describe("with two finished stages", () => {
  test.use({ viewport: { width: 1280, height: 700 } });

  test("opening one folds the other, and the open one's head stays at the top while it is read", async ({
    page,
    weavie,
  }) => {
    const surface = await createAcpSession(page, "workflow-one-open");
    await writeWorkflowSource(
      sessionWorktrees(weavie.workspace)[0]!,
      "three",
      `id: three
description: A long stage, one that completes itself, and one that keeps working.
stages:
  - id: draft
    run: { prompt: "say:${lines(40)}" }
  - id: polish
    run: { prompt: 'mcp:completeStage:{"outputs":{},"summary":"Polished it."}' }
  - id: ship
    run: { prompt: "say:${lines(40).replaceAll("Draft", "Ship")}" }
`,
    );
    await workflowTool(surface, "runCommand", {
      id: "weavie.workflow.run",
      args: { workflow: "three", inputs: {} },
    });
    await expect(surface.getByText("Draft line 39.")).toBeVisible();
    // Sent without waiting on its reply, which folds away with the stage it completes.
    await submitAcpDraft(
      surface,
      `mcp:completeStage:${JSON.stringify({ outputs: {}, summary: "Drafted it." })}`,
    );
    const draft = stageOf(page, surface, "draft");
    const polish = stageOf(page, surface, "polish");
    await expect(surface.getByText("Ship line 39.")).toBeVisible();
    // A long reply can pin the reader at its start. Finished stages fold when the reader returns to the bottom.
    await surface.locator(".agent-transcript-scroller").press("End");
    await expect(draft).toHaveAttribute("data-rail-state", "folded");
    // Flake 2026-12-09 04:06 UTC, https://github.com/Kapps/weavie/actions/runs/48222829942 — polish stayed open: the
    // short pane pinned polish's reply at its start line before ship began, and any pin held folds. Fix: only a reader
    // who scrolled away holds folds (AgentPaneScroll).
    await expect(polish).toHaveAttribute("data-rail-state", "folded");

    await draft.scrollIntoViewIfNeeded();
    await draft.locator("button[aria-expanded]").click();
    await expect(draft).toHaveAttribute("data-rail-state", "opened");
    await polish.scrollIntoViewIfNeeded();
    await expect(polish).toBeInViewport();
    const top = (await polish.boundingBox())!.y;
    await polish.locator("button[aria-expanded]").click();
    await expect(polish).toHaveAttribute("data-rail-state", "opened");
    await expect(draft).toHaveAttribute("data-rail-state", "folded");
    await expect.poll(async () => Math.abs((await polish.boundingBox())!.y - top)).toBeLessThan(2);

    // Read from inside the long stage: its own row is above the pane, so its head is held at the top.
    await draft.scrollIntoViewIfNeeded();
    await draft.locator("button[aria-expanded]").click();
    await expect(draft).toHaveAttribute("data-rail-state", "opened");
    const pinned = surface.locator(".agent-rail-pinned");
    await expect(pinned).toHaveCount(0);
    await surface.locator(".agent-transcript-scroller").hover();
    await page.mouse.wheel(0, 400);
    await expect(surface.getByText("Draft line 20.")).toBeVisible();
    await expect(pinned.locator(".agent-rail-name")).toHaveText("draft");
    const paneTop = (await surface.locator(".agent-transcript-scroller").boundingBox())!.y;
    expect(Math.abs((await pinned.boundingBox())!.y - paneTop)).toBeLessThan(2);

    // Folding from the held head leaves the stage's row in view.
    await pinned.locator("button[aria-expanded]").click();
    await expect(draft).toHaveAttribute("data-rail-state", "folded");
    await expect(pinned).toHaveCount(0);
    await expect(draft).toBeInViewport();
  });
});

test.describe("with progress folded, as the app ships", () => {
  test.use({ progressDisplay: "folded" });

  test("a folded stage hides its turn's work line with it", async ({ page, weavie }) => {
    const surface = await createAcpSession(page, "workflow-fold-work");
    await writeWorkflowSource(
      sessionWorktrees(weavie.workspace)[0]!,
      "working",
      `id: working
description: A stage that uses tools, then one that keeps working.
stages:
  - id: draft
    run: { prompt: rich }
  - id: ship
    run: { prompt: Ship it }
`,
    );
    await workflowTool(surface, "runCommand", {
      id: "weavie.workflow.run",
      args: { workflow: "working", inputs: {} },
    });
    const draft = stageOf(page, surface, "draft");
    const workLines = surface.locator(".agent-entry-updates");
    await expect(workLines).not.toHaveCount(0);

    // Sent without waiting on its reply, which folds away with the stage it completes.
    await submitAcpDraft(
      surface,
      `mcp:completeStage:${JSON.stringify({ outputs: {}, summary: "Drafted it." })}`,
    );
    await expect(stageOf(page, surface, "ship")).toHaveAttribute("data-rail-state", "live");
    await expect(draft).toHaveAttribute("data-rail-state", "folded");
    await expect(workLines).toHaveCount(0);
    await draft.locator("button[aria-expanded]").click();
    await expect(workLines).not.toHaveCount(0);
  });
});

test.describe("a stage out of view", () => {
  test.use({ viewport: { width: 1280, height: 900 } });

  test("a finding citation can be read while its stage stays folded, then revealed in its group", async ({
    page,
    weavie,
  }) => {
    const surface = await createAcpSession(page, "workflow-finding-link");
    await writeWorkflowSource(
      sessionWorktrees(weavie.workspace)[0]!,
      "review",
      `id: review
description: Review findings, then publish.
stages:
  - id: inspect
    stages:
      - id: trace
        run: { prompt: Trace it }
  - id: publish
    run: { prompt: Publish it }
`,
    );
    await workflowTool(surface, "runCommand", {
      id: "weavie.workflow.run",
      args: { workflow: "review", inputs: {} },
    });
    await expect(surface.getByText("echo: Trace it")).toBeVisible();
    const paragraphs = Array.from({ length: 40 }, (_, i) => `Trace line ${i}.`).join("\n\n");
    await submitAcpDraft(surface, `say:${paragraphs}`);
    await expect(
      surface.locator(".agent-tone-assistant", { hasText: "Trace line 39." }),
    ).toBeVisible();
    await submitAcpDraft(
      surface,
      'block-parallel:claude:pinFinding:{"id":"touch-end-jump","title":"Touch jumps at release."}\n{"id":"first","title":"The first finding."}',
    );
    const title = surface.locator(".agent-finding-title");
    await expect(title).toHaveText("The first finding.");
    await submitAcpDraft(surface, 'mcp:completeStage:{"outputs":{},"summary":"Traced it."}');
    await expect(surface.getByText("echo: Publish it")).toBeVisible();
    const group = stageOf(page, surface, "inspect");
    await expect(group).toHaveAttribute("data-rail-state", "folded");
    await expect(title).toHaveCount(0);

    await submitAcpDraft(surface, `say:${paragraphs}\n\nSee \`touch-end-jump\`.`);
    await surface.locator(".agent-finding-ref", { hasText: "touch-end-jump" }).click();
    const peek = page.getByRole("dialog", { name: "Quick peek" });
    await expect(peek).toContainText("Touch jumps at release.");
    await expect(group).toHaveAttribute("data-rail-state", "folded");
    await peek.getByRole("button", { name: "View in conversation" }).click();
    await expect(title).toHaveText("Touch jumps at release.");
    await expect(title).toBeInViewport();
  });

  test("clicking its block in the header scrolls to its row, opened", async ({ page, weavie }) => {
    const surface = await createAcpSession(page, "workflow-reveal");
    await writeWorkflowSource(
      sessionWorktrees(weavie.workspace)[0]!,
      "folding",
      folding("Drafted it."),
    );
    await workflowTool(surface, "runCommand", {
      id: "weavie.workflow.run",
      args: { workflow: "folding", inputs: {} },
    });
    const draft = stageOf(page, surface, "draft");
    await expect(draft).toHaveAttribute("data-rail-state", "folded");
    const blocks = surface.locator(".pane-head .pane-run-block");
    await expect(blocks).toHaveCount(2);
    await expect(blocks.first()).toHaveAttribute("title", "draft · Drafted it.");
    await submitAcpDraft(
      surface,
      `say:${Array.from({ length: 40 }, (_, i) => `Later line ${i}.`).join("\n\n")}`,
    );
    await expect(
      surface.locator(".agent-tone-assistant", { hasText: "Later line 39." }),
    ).toBeVisible();
    await expect(draft).not.toBeInViewport();

    await blocks.first().click();
    await expect(draft).toHaveAttribute("data-rail-state", "opened");
    await expect(draft).toBeInViewport();
    await expect(
      surface.locator(".agent-virtual-row", { hasText: "completeStage: Complete." }),
    ).toHaveClass(/agent-row-rail-past/);
  });
});

// Both stages complete themselves, so the run reaches done with no composer call of the harness.
const FINISHING = `id: finishing
description: Two stages that complete themselves, then the closing summary.
stages:
  - id: draft
    run: { prompt: 'mcp:completeStage:{"outputs":{},"summary":"Drafted it."}' }
  - id: ship
    run: { prompt: 'mcp:completeStage:{"outputs":{},"summary":"Shipped it."}' }
`;

test("a finished run asks for its closing summary, which follows its folded stages", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "workflow-summary");
  await writeWorkflowSource(sessionWorktrees(weavie.workspace)[0]!, "finishing", FINISHING);
  await workflowTool(surface, "runCommand", {
    id: "weavie.workflow.run",
    args: { workflow: "finishing", inputs: {} },
  });

  // The summary turn is the run's own, so it shows no prompt; the agent's answer follows the rail.
  const summary = surface.locator(".agent-virtual-row", {
    hasText: "Summarise this run for the user",
  });
  await expect(summary).toHaveCount(1);
  await expect(summary.locator(".agent-tone-user")).toHaveCount(0);
  await expect(summary).toContainText("echo: Workflow finishing finished.");
  await expect(summary).not.toHaveClass(/agent-row-rail-frame/);
  await expect(surface.locator(".agent-rail-title .agent-rail-outcome")).toHaveText("finished");
  for (const name of ["draft", "ship"])
    await expect(stageOf(page, surface, name)).toHaveAttribute("data-rail-state", "folded");
  await expect(surface.locator(".pane-head .pane-run-label")).toHaveText("done");

  // The summary belongs to no stage, so opening one shows that stage's rows and leaves it in place.
  await stageOf(page, surface, "ship").locator("button[aria-expanded]").click();
  await expect(stageOf(page, surface, "ship")).toHaveAttribute("data-rail-state", "opened");
  await expect(summary).toHaveCount(1);
  await expect(summary).not.toHaveClass(/agent-row-rail-frame/);
});

// The first stage completes itself once the test releases it, so the reader can scroll up while it finishes.
const HOLDING = `id: holding
description: A stage that waits to be released, then one that keeps working.
stages:
  - id: draft
    run: { prompt: 'hold-then:mcp:completeStage:{"outputs":{},"summary":"Drafted it."}' }
  - id: ship
    run: { prompt: Ship it }
`;

test.describe("a reader scrolled up", () => {
  test.use({ viewport: { width: 1280, height: 900 } });

  test("keeps a stage that finished while they read open until they return to the bottom", async ({
    page,
    weavie,
  }) => {
    const surface = await createAcpSession(page, "workflow-hold");
    const worktree = sessionWorktrees(weavie.workspace)[0]!;
    await writeWorkflowSource(worktree, "holding", HOLDING);
    await submitAcpDraft(
      surface,
      `say:${Array.from({ length: 40 }, (_, i) => `Earlier line ${i}.`).join("\n\n")}`,
    );
    await expect(
      surface.locator(".agent-tone-assistant", { hasText: "Earlier line 39." }),
    ).toBeVisible();
    await workflowTool(surface, "runCommand", {
      id: "weavie.workflow.run",
      args: { workflow: "holding", inputs: {} },
    });
    const draft = stageOf(page, surface, "draft");
    await expect(draft).toHaveAttribute("data-rail-state", "live");
    await surface.locator(".agent-transcript-scroller").hover();
    await page.mouse.wheel(0, -300);
    await expect(surface.locator(".agent-transcript-scroller")).toHaveJSProperty("scrollTop", -300);
    await writeFile(join(worktree, "release-hold"), "");
    await expect(surface.locator(".pane-head .pane-run")).toContainText("ship");

    // Finished while the reader was up, it stays open until they return to the bottom.
    await expect(draft).toHaveAttribute("data-rail-state", "open");

    await page.mouse.wheel(0, 5000);
    await expect(draft).toHaveAttribute("data-rail-state", "folded");
    await expect(
      surface.locator(".agent-virtual-row", { hasText: "completeStage: Complete." }),
    ).toHaveCount(0);
  });
});

test("a BTW card asked in a live stage stops working, takes replies and collapses", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "workflow-btw");
  await writeWorkflowSource(sessionWorktrees(weavie.workspace)[0]!, "rail", RAIL);
  await workflowTool(surface, "runCommand", {
    id: "weavie.workflow.run",
    args: { workflow: "rail", inputs: {} },
  });
  await expect(stageOf(page, surface, "change")).toHaveAttribute("data-rail-state", "live");
  await expect(surface.getByText("echo: Change it")).toBeVisible();

  await submitAcpDraft(surface, "/btw hold");
  const aside = surface.locator(".agent-aside");
  await expect(aside.getByText("thinking", { exact: true })).toBeVisible();
  await aside.getByRole("button", { name: "Stop" }).click();
  await expect(aside.getByRole("button", { name: "Stop" })).toHaveCount(0);
  await expect(aside.getByText("thinking", { exact: true })).toHaveCount(0);

  await aside.getByRole("button", { name: "Reply", exact: true }).click();
  const reply = aside.getByRole("textbox", { name: "Reply to BTW" });
  await reply.fill("side detail");
  await reply.press("Enter");
  await expect(aside).toContainText("echo: side detail");
  await aside.getByRole("button", { name: "Collapse BTW", exact: true }).click();
  await expectHeaderOnlyCard(aside);
});

test.describe("with stage and activity folding", () => {
  test.use({ progressDisplay: "folded" });

  async function startReview(page: Page, workspace: string, context: string, prompt: string) {
    const surface = await createAcpSession(page, "carry-question");
    await writeWorkflowSource(
      sessionWorktrees(workspace)[0]!,
      "carry-question",
      `id: carry-question
description: Carry a pending question into review.
stages:
  - id: change
    context: ${context}
    run: { prompt: complete-stage-with-question }
  - id: review
    run: { prompt: ${prompt} }
`,
    );
    await submitAcpDraft(
      surface,
      'mcp:runCommand:{"id":"weavie.workflow.run","args":{"workflow":"carry-question","inputs":{}}}',
    );
    const change = stageOf(page, surface, "change");
    await expect(change).toHaveAttribute("data-rail-state", "folded");
    await expect(stageOf(page, surface, "review")).toHaveAttribute("data-rail-state", "live");
    const question = surface
      .locator(".agent-entry-question")
      .filter({ hasText: "Which layout should I use?" });
    await expect(question).toContainText("Question from change");
    return { surface, change, question };
  }

  for (const context of ["continue", "fresh"]) {
    test(`a ${context} stage's answer and late reply stay together after reload`, async ({
      page,
      weavie,
    }) => {
      const { surface, change, question } = await startReview(
        page,
        weavie.workspace,
        context,
        "Review the change",
      );
      await question.getByText("Compact", { exact: true }).click();
      const reply = surface.getByText("I’ll use the compact layout.", { exact: true });
      await expect(reply).toBeVisible();
      await expect(question.locator(".agent-answer-summary")).toHaveText("Compact");
      await expect(change).toHaveAttribute("data-rail-state", "folded");
      await change.locator("button[aria-expanded]").click();
      const original = surface.locator(".agent-entry-question");
      await original.locator(".agent-request-details > summary").click();
      await expect(original.locator(".agent-input-choice.chosen")).toHaveText("Compact");
      await expect(reply).toHaveCount(1);
      await change.locator("button[aria-expanded]").click();
      await expect(reply).toBeVisible();
      await page.reload();
      await expect(change).toHaveAttribute("data-rail-state", "folded");
      await expect(question.locator(".agent-answer-summary")).toHaveText("Compact");
      await expect(reply).toBeVisible();
    });
  }

  test("answering a folded stage in review lets the next stage run", async ({ page, weavie }) => {
    const surface = await createAcpSession(page, "late-answer");
    const worktree = sessionWorktrees(weavie.workspace)[0]!;
    await writeWorkflowSource(
      worktree,
      "late-answer",
      `id: late-answer
description: Answer Draft in Review before Build starts.
stages:
  - id: draft
    context: fresh
    run: { prompt: hold-after-question }
  - id: review
    run: { prompt: Review the layout }
  - id: build
    run: { prompt: Build the layout }
`,
    );
    await submitAcpDraft(
      surface,
      'mcp:runCommand:{"id":"weavie.workflow.run","args":{"workflow":"late-answer","inputs":{}}}',
    );
    const draft = stageOf(page, surface, "draft");
    const question = surface.locator(".agent-entry-question");
    await expect(draft).toHaveAttribute("data-rail-state", "live");
    await expect(question).toContainText("Which layout should I use?");
    await writeFile(join(worktree, "release-hold"), "");
    await expect(surface.getByText("Review the layout", { exact: true })).toBeVisible();
    await expect(draft).toHaveAttribute("data-rail-state", "folded");
    await question.getByText("Compact", { exact: true }).click();
    const summary = question.locator("summary");
    const reply = surface.getByText("I’ll use the compact layout.", { exact: true });
    await expect(reply).toBeVisible();
    await expect(summary.locator(".agent-answer-label")).toHaveText(
      "Which layout should I use? → Compact",
    );
    await expect(summary.locator(".agent-answer-stage")).toHaveText("draft");
    const joined = surface.locator(".agent-row-answer-reply");
    await expect(joined).toContainText("I’ll use the compact layout.");
    await expect(joined.locator(".agent-entry-label")).not.toBeVisible();
    await summary.focus();
    await page.keyboard.press("Enter");
    await expect(question.locator(".agent-input-choice.chosen")).toHaveText("Compact");
    await summary.click();
    await expect(question.locator(".agent-input-choice")).toHaveCount(0);
    await submitAcpDraft(surface, 'mcp:completeStage:{"outputs":{},"summary":"Review done"}');
    const build = surface.getByText("echo: Build the layout", { exact: true });
    await expect(build).toBeVisible();
    await expect(stageOf(page, surface, "review")).toHaveAttribute("data-rail-state", "folded");
    await expect(reply).toBeVisible();
    await expect(summary).toContainText("Compact");
    expect((await reply.boundingBox())!.y).toBeLessThan((await build.boundingBox())!.y);
  });

  test("finishing a fresh conversation explains why the unanswered card closed", async ({
    page,
    weavie,
  }) => {
    const { surface, change, question } = await startReview(
      page,
      weavie.workspace,
      "fresh",
      "Review the change",
    );
    await submitAcpDraft(surface, 'mcp:completeStage:{"outputs":{},"summary":"Review done"}');
    await expect(surface.locator(".agent-rail-title .agent-rail-outcome")).toHaveText("finished");
    await expect(question).toContainText("The workflow ended before you answered.");
    await expect(question.locator(".agent-choice-row")).toHaveCount(0);
    await expect(change).toHaveAttribute("data-rail-state", "folded");
    await page.reload();
    await expect(question).toContainText("The workflow ended before you answered.");
  });

  test("a newer question keeps its frame and keyboard shortcuts after a carried one", async ({
    page,
    weavie,
  }) => {
    const { surface, question } = await startReview(page, weavie.workspace, "continue", "input");
    const newer = surface.locator(".agent-entry-question").filter({ hasText: "Which value?" });
    await expect(newer.locator(".agent-choice-key").first()).toBeVisible();
    await expect(question.locator(".agent-choice-key")).toHaveCount(0);
    const row = surface
      .locator(".agent-virtual-row")
      .filter({ has: page.locator(".agent-entry-question", { hasText: "Which value?" }) });
    expect(await row.evaluate((el) => getComputedStyle(el, "::after").borderTopWidth)).toBe("1px");
    await question.getByText("Compact", { exact: true }).click();
    await expect(surface.getByText("I’ll use the compact layout.", { exact: true })).toBeVisible();
    await expect(newer.locator(".agent-choice-key").first()).toBeVisible();
  });
});
