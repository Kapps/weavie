import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";

test("all and collapsed retain complete thought history with ordinary prose typography", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "thought-history");
  await surface.locator(".pane-fullscreen").click();
  await submitAcpDraft(surface, "thought-disclosures");
  await expect(surface.locator(".agent-entry-result")).toContainText(
    "Thought disclosure checks complete.",
  );
  const thoughts = surface.locator(".agent-entry-thought");
  await expect(thoughts.locator("details")).toHaveCount(2);
  await expect(thoughts.locator("details[open]")).toHaveCount(0);
  await submitAcpDraft(surface, 'mcp:setSetting:{"key":"agent.thoughtDisplay","value":"all"}');
  await expect(thoughts).toHaveCount(2);
  await expect(thoughts.locator("summary")).toHaveCount(0);
  await expect(thoughts.first()).toContainText("The first thought stays available for inspection.");
  await expect(thoughts.last()).toContainText("The streamed continuation remains readable.");
  const typography = await thoughts.evaluateAll((entries) =>
    entries.flatMap((entry) => {
      const body = getComputedStyle(entry.querySelector(".agent-markdown")!);
      return [...entry.querySelectorAll("h1, h2, h3, h4, strong, em")].map((element) => {
        const style = getComputedStyle(element);
        return {
          size: style.fontSize,
          weight: style.fontWeight,
          bodySize: body.fontSize,
          bodyWeight: body.fontWeight,
        };
      });
    }),
  );
  expect(typography).toHaveLength(3);
  for (const style of typography) {
    expect(style.size).toBe(style.bodySize);
    expect(style.weight).toBe(style.bodyWeight);
  }
  await submitAcpDraft(
    surface,
    'mcp:setSetting:{"key":"agent.thoughtDisplay","value":"collapsed"}',
  );
  await expect(thoughts.locator("details")).toHaveCount(2);
  await expect(thoughts.locator("details[open]")).toHaveCount(0);
  await thoughts.last().locator("summary").click();
  await expect(thoughts.last()).toContainText("The streamed continuation remains readable.");
  await expect(thoughts.last().locator("pre")).toContainText("y".repeat(240));
  await page.reload();
  await expect(surface.locator(".agent-entry-result").last()).toContainText("setSetting:");
  // The reloaded pane is short enough to scroll the first thought out of the rendered rows.
  await surface.locator(".agent-transcript-scroller").hover();
  await expect(async () => {
    await page.mouse.wheel(0, -2000);
    await expect(thoughts.locator("details")).toHaveCount(2, { timeout: 500 });
  }).toPass();
});

for (const mode of ["all", "collapsed"]) {
  test(`assistant steering replies remain visible with ${mode} thinking`, async ({
    page,
    weavie,
  }) => {
    const surface = await createAcpSession(page, `steer-message-${mode}`);
    await surface.locator(".pane-fullscreen").click();
    await submitAcpDraft(
      surface,
      `mcp:setSetting:{"key":"agent.thoughtDisplay","value":"${mode}"}`,
    );
    await expect(surface.locator(".agent-entry-result")).toContainText("setSetting:");
    const workspace = sessionWorktrees(weavie.workspace)[0]!;
    await writeFile(join(workspace, "hold-steer-reply"), "");
    await writeFile(join(workspace, "hold-steer-finish"), "");
    await submitAcpDraft(surface, "steer-visibility-message");
    await expect(surface).toContainText("Inspecting the build before your question.");
    await submitAcpDraft(surface, "What agent is doing the building?");
    await expect(
      surface.locator(".agent-entry-message.agent-tone-user", {
        hasText: "What agent is doing the building?",
      }),
    ).toBeVisible();
    await writeFile(join(workspace, "release-steer-reply"), "");
    const reply = surface.locator(".agent-entry-message.agent-tone-assistant", {
      hasText: "I’m running the build directly in this session.",
    });
    await expect(reply.locator(".agent-markdown")).toBeVisible();
    await expect(surface.locator(".agent-entry-activity")).toHaveCount(1);
    await expect(surface.locator(".agent-turn-toggle")).toContainText("2 steps");
    await writeFile(join(workspace, "release-steer-finish"), "");
    await expect(surface.locator(".agent-entry-result").last()).toContainText("Build verified.");
    await expect(reply.locator(".agent-markdown")).toBeVisible();
    await page.reload();
    await expect(reply.locator(".agent-markdown")).toBeVisible();
    await submitAcpDraft(surface, "Next exchange");
    await expect(surface.locator(".agent-entry-result").last()).toContainText(
      "echo: Next exchange",
    );
    await expect(reply.locator(".agent-markdown")).toBeVisible();
  });
}

test.describe("with a turn's work folded", () => {
  test.use({ progressDisplay: "folded" });
  for (const kind of ["message", "thought"]) {
    test(`the ${kind} that answers a steer stays in the conversation`, async ({ page, weavie }) => {
      const surface = await createAcpSession(page, `steer-folded-${kind}`);
      const workspace = sessionWorktrees(weavie.workspace)[0]!;
      await writeFile(join(workspace, "hold-steer-reply"), "");
      await writeFile(join(workspace, "hold-steer-finish"), "");
      await submitAcpDraft(surface, `steer-visibility-${kind}`);
      const line = surface.locator(".agent-updates-toggle");
      await expect(line).toContainText("Working · 1 step · 1 thought");
      await submitAcpDraft(surface, "What agent is doing the building?");
      await expect(
        surface.locator(".agent-entry-message.agent-tone-user", {
          hasText: "What agent is doing the building?",
        }),
      ).toBeVisible();
      await writeFile(join(workspace, "release-steer-reply"), "");
      const answer = surface.locator(`.agent-entry-${kind} .agent-markdown`, {
        hasText: "I’m running the build directly in this session.",
      });
      if (kind === "message")
        await expect(
          surface.getByText("I’ll check who is building.", { exact: true }),
        ).toBeVisible();
      await expect(answer).toBeVisible();
      await writeFile(join(workspace, "release-steer-finish"), "");
      await expect(surface.locator(".agent-entry-result").last()).toContainText("Build verified.");
      await expect(answer).toBeVisible();
      await expect(surface).not.toContainText("Checking the build result.");
      await expect(line).toHaveCount(1);
      await page.reload();
      await expect(answer).toBeVisible();
    });
  }
});
