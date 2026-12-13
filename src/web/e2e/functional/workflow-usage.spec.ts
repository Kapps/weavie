import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { runCommand, showParked } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { type HeadlessHost, restartAndReconnect } from "../harness/weavie-host";
import { reviewerAcp, workflowTool, writeWorkflow } from "../harness/workflows";

test.use({ workspaceSeed: reviewerAcp, hasTouch: true });

test("stage and session previews reconcile distinct receipts and preserve gaps after reopening", async ({
  page,
  weavie,
}) => {
  test.slow(); // The second host startup reopens the saved account in a different process.
  const surface = await createAcpSession(page, "usage-review");
  const worktree = sessionWorktrees(weavie.workspace)[0]!;
  await writeWorkflow(
    worktree,
    "usage-review",
    `  - id: review
    context: fresh
    run: { prompt: Review the changes }
  - id: handoff
    run: { prompt: Send the handoff }
`,
  );

  // runCommand starts the run inside an ordinary turn. The fresh review closes its visit before returning its receipt.
  await writeFile(
    join(worktree, "respond-when"),
    JSON.stringify([
      {
        contains: "mcp:runCommand:",
        usage: { totalTokens: 250, inputTokens: 200, outputTokens: 50 },
      },
      {
        contains: "Review the changes",
        with: 'mcp:completeStage:{"outputs":{},"summary":"Review finished"}',
        update: {
          sessionUpdate: "usage_update",
          used: 100,
          size: 4096,
          cost: { amount: 0.05, currency: "USD" },
        },
        usage: {
          totalTokens: 1000,
          inputTokens: 800,
          cachedReadTokens: 300,
          outputTokens: 200,
          thoughtTokens: 50,
        },
      },
      { contains: "Send the handoff", with: "say:Handoff ready." },
      {
        contains: "Check the handoff again",
        with: "say:Handoff checked again.",
        usage: { totalTokens: 250 },
      },
      { contains: "mcp:consultAgent:" },
      {
        contains: "Verify the release notes",
        with: "say:Release notes verified.",
        usage: { totalTokens: 125 },
      },
    ]),
  );
  await workflowTool(surface, "runCommand", {
    id: "weavie.workflow.run",
    args: { workflow: "usage-review", inputs: {} },
  });
  await expect(surface.getByText("Handoff ready.", { exact: true })).toBeVisible();

  const preview = page.getByRole("tooltip");
  const figure = (label: string) =>
    preview
      .locator(".agent-usage-tooltip-section")
      .filter({
        has: page.getByText(label, { exact: true }),
      })
      .locator(".agent-usage-tooltip-value");
  const headline = figure("Tokens · cost").first();
  const cost = figure("Tokens · cost").nth(1);
  const stage = (name: string) =>
    surface.locator(".agent-transcript .agent-rail-stage").filter({
      has: page.locator(".agent-rail-name", { hasText: new RegExp(`^${name}$`) }),
    });
  const duration = (name: string) =>
    stage(name).getByRole("button", { name: `Usage for ${name}`, exact: false });
  const session = surface.locator(".agent-status-usage");

  await test.step("hover a finished visit without opening its transcript", async () => {
    await expect(stage("review")).toHaveAttribute("data-rail-state", "folded");
    const disclosure = stage("review").locator("button[aria-expanded]");
    await disclosure.hover();
    await expect(preview).toBeHidden();
    await disclosure.click();
    await expect(stage("review")).toHaveAttribute("data-rail-state", "opened");
    await expect(preview).toBeHidden();
    await disclosure.click();
    await duration("review").hover();
    await expect(headline).toHaveText("1,000");
    await expect(figure("Input / output")).toHaveText(["800", "200"]);
    await expect(figure("Cache read / write")).toHaveText(["300", "—"]);
    await expect(figure("Reasoning")).toHaveText("50");
    await expect(cost).toHaveText("$0.05");
    await expect(stage("review")).toHaveAttribute("data-rail-state", "folded");
  });

  await test.step("Tab from disclosure to duration and inspect without unfolding", async () => {
    await page.mouse.move(0, 0);
    const disclosure = stage("review").locator("button[aria-expanded]");
    await disclosure.focus();
    await disclosure.press("Tab");
    await expect(duration("review")).toBeFocused();
    await expect(headline).toHaveText("1,000");
    await duration("review").press("Escape");
    await expect(preview).toBeHidden();
    await duration("review").press("Enter");
    await expect(headline).toHaveText("1,000");
    await expect(disclosure).toHaveAttribute("aria-expanded", "false");
    await duration("review").press("Escape");
  });

  await test.step("tap the duration and dismiss its preview at narrow width", async () => {
    const viewport = page.viewportSize()!;
    await page.setViewportSize({ width: 480, height: viewport.height });
    await page.getByRole("button", { name: "Agent", exact: true }).tap();
    await duration("handoff").tap();
    await expect(headline).toHaveText("Unavailable");
    await expect(preview).toBeInViewport({ ratio: 1 });
    await stage("handoff").locator(".agent-rail-name").tap();
    await expect(preview).toBeHidden();
    await page.setViewportSize(viewport);
  });

  const expectSession = async (total: string) => {
    await session.hover();
    await expect(headline).toHaveText(total);
    await expect(cost).toHaveText("$0.05*");
    await expect(figure("Outside workflows")).toHaveText(["250", ""]);
  };

  await test.step("inspect session usage without a context-window reading", () =>
    expectSession("1,250*"));
  await test.step("a later turn in the same conversation counts its own reported usage", async () => {
    await submitAcpDraft(surface, "Check the handoff again");
    await expect(surface.getByText("Handoff checked again.", { exact: true })).toBeVisible();
    await expect(preview).toBeHidden();
    await session.click();
    await expect(headline).toHaveText("1,500*");
  });
  await test.step("the same visit owns its cross-provider consult", async () => {
    await workflowTool(surface, "consultAgent", {
      provider: "reviewer-acp",
      model: "beta",
      prompt: "Verify the release notes",
    });
    await duration("handoff").scrollIntoViewIfNeeded();
    await duration("handoff").hover();
    await expect(headline).toHaveText("375*");
    await expect(preview).toContainText("* Not reported: agent turn");
  });
  await test.step("unload and reopen the session with its recorded spend", async () => {
    const composer = surface.locator("[data-agent-composer] textarea");
    await runCommand(page, "Unload Session");
    await showParked(page);
    await page.locator('.session-chip.unloaded[title^="usage-review"]').click();
    // A reopened session focuses its composer when its load replies, which can land after the hover (Windows CI,
    // 2026-12-13, https://github.com/Kapps/weavie/actions/runs/49048431273). Blur, hover, then focus replays that.
    await expect(composer).toBeFocused();
    await composer.blur();
    await expectSession("1,625*");
    await composer.focus();
    await expect(headline).toHaveText("1,625*");
  });
  await test.step("restart the host and reconcile the same totals", async () => {
    await restartAndReconnect(page, weavie as HeadlessHost);
    await expect(surface.locator("[data-agent-composer]")).toHaveAttribute(
      "data-agent-controls-ready",
      "true",
    );
    await expectSession("1,625*");
    const currentStage = surface.locator(".agent-rail-pinned .agent-rail-name");
    await expect(currentStage).toHaveText("handoff");
    await page.mouse.move(0, 0);
    await expect(preview).toBeHidden();
    await surface
      .locator(".agent-rail-pinned")
      .getByRole("button", { name: /Usage for handoff/ })
      .hover();
    await expect(headline).toHaveText("375*");
    await expect(preview).toContainText("* Not reported: agent turn");
  });
});
