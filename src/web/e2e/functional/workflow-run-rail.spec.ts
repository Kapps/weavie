import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Locator, Page } from "@playwright/test";
import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { runCommand } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { answerWorkflow, workflowTool, writeWorkflowSource } from "../harness/workflows";

// Tall enough that the virtualized transcript keeps the whole short rail mounted.
test.use({ viewport: { width: 1280, height: 2000 } });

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
  surface.locator(".agent-rail-stage").filter({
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
    await expect(stage(page, "polish").locator(".agent-rail-time")).toHaveCount(0);
    await surface.locator(".pane-fullscreen").click();
    const timeColumn = (name: string) =>
      stage(page, name)
        .locator(".agent-rail-head")
        .evaluate((head) => getComputedStyle(head).gridTemplateColumns.split(" ").at(-1));
    expect(await timeColumn("polish")).toBe(await timeColumn("change"));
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

test("a finished stage folds to its row once the next starts, and opens on its panel where it was clicked", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "workflow-fold");
  const summary =
    "Traced the model warning to four saved sessions. Each time a session resumed, it replayed a stored warning even when the selected model already matched.\nThe final session resumed without replaying the warning.";
  await writeWorkflowSource(sessionWorktrees(weavie.workspace)[0]!, "folding", folding(summary));
  await workflowTool(surface, "runCommand", {
    id: "weavie.workflow.run",
    args: { workflow: "folding", inputs: {} },
  });
  const draft = stageOf(page, surface, "draft");
  const draftReply = surface.locator(".agent-virtual-row", { hasText: "completeStage: Complete." });

  await expect(stageOf(page, surface, "ship")).toHaveAttribute("data-rail-state", "live");
  await expect(draft).toHaveAttribute("data-rail-state", "folded");
  await expect(draftReply).toHaveCount(0);
  // Flake 2026-12-06 23:48 UTC, https://github.com/Kapps/weavie/actions/runs/47717391690 — top was read before ship's
  // reply landed; that reply then took the Results header from the runCommand row above, moving draft up 36px. Fix:
  // measure once ship's reply is in.
  await expect(surface.getByText("echo: Ship it")).toBeVisible();

  const ship = stageOf(page, surface, "ship");
  for (const slot of [".agent-rail-name", ".agent-rail-outcome"]) {
    expect((await draft.locator(slot).boundingBox())!.x).toBe(
      (await ship.locator(slot).boundingBox())!.x,
    );
  }
  const outcome = draft.locator(".agent-rail-outcome");
  await expect(outcome).toHaveText(summary.split("\n")[0]!);
  const foldedHeight = (await outcome.boundingBox())!.height;
  expect(await outcome.evaluate((el) => el.scrollWidth > el.clientWidth)).toBe(true);

  const top = (await draft.boundingBox())!.y;
  await draft.getByRole("button").click();
  await expect(draft).toHaveAttribute("data-rail-state", "opened");
  await expect(draftReply).toHaveClass(/agent-row-rail-panel/);
  await expect(outcome).toHaveText(summary);
  expect((await outcome.boundingBox())!.height).toBeGreaterThan(foldedHeight);
  expect(await outcome.evaluate((el) => el.scrollWidth <= el.clientWidth)).toBe(true);
  expect(Math.abs((await draft.boundingBox())!.y - top)).toBeLessThan(2);
  await runCommand(page, "Increase Font Size");
  await expect(outcome).toHaveCSS("font-size", "17px");
  await expect(draft.locator(".agent-rail-name")).toHaveCSS("font-size", "13px");
  await expect(
    stageOf(page, surface, "ship").locator(
      "xpath=ancestor::div[contains(@class,'agent-virtual-row')]",
    ),
  ).not.toHaveClass(/agent-row-rail-panel/);

  await draft.getByRole("button").click();
  await expect(draft).toHaveAttribute("data-rail-state", "folded");
  await expect(draftReply).toHaveCount(0);
  await page.setViewportSize({ width: 780, height: 1600 });
  const name = draft.locator(".agent-rail-name");
  await expect
    .poll(async () => (await outcome.boundingBox())!.y - (await name.boundingBox())!.y)
    .toBeGreaterThan(0);
  expect((await outcome.boundingBox())!.x).toBe((await name.boundingBox())!.x);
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
    await draft.getByRole("button").click();
    await expect(workLines).not.toHaveCount(0);
  });
});

test.describe("a stage out of view", () => {
  test.use({ viewport: { width: 1280, height: 900 } });

  test("a finding link opens its folded group and stage and scrolls to the selected finding", async ({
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
    ).toHaveClass(/agent-row-rail-panel/);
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
  await expect(summary).not.toHaveClass(/agent-row-rail-panel/);
  await expect(surface.locator(".agent-rail-title .agent-rail-outcome")).toHaveText("finished");
  for (const name of ["draft", "ship"])
    await expect(stageOf(page, surface, name)).toHaveAttribute("data-rail-state", "folded");
  await expect(surface.locator(".pane-head .pane-run-label")).toHaveText("done");

  // The summary belongs to no stage, so opening one shows that stage's rows and leaves it in place.
  await stageOf(page, surface, "ship").getByRole("button").click();
  await expect(stageOf(page, surface, "ship")).toHaveAttribute("data-rail-state", "opened");
  await expect(summary).toHaveCount(1);
  await expect(summary).not.toHaveClass(/agent-row-rail-panel/);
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
