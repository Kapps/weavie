import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Locator } from "@playwright/test";
import { createAcpSession } from "../harness/acp-session";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { workflowTool } from "../harness/workflows";

test.use({ timezoneId: "Pacific/Honolulu" });

// Flake 2026-12-13 01:11 UTC (Windows): https://github.com/kapps/weavie/actions/runs/49048431273/job/150873580948 — not a
// flake: the Windows .cmd wrapper ran with echo on, so each run's output began with cmd's prompt and the command line; the
// wrapper now starts with `@echo off`.
test("a workspace launcher's retained runs open the source captured before each run", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "deploy-watch");
  const worktree = sessionWorktrees(weavie.workspace)[0]!;
  const original = [
    'import { renameSync } from "node:fs";',
    "",
    "const limit = 85;",
    "console.log(`CPU limit: ${limit}%`);",
    'renameSync(new URL("./next.mjs", import.meta.url), new URL(import.meta.url));',
    "",
  ].join("\n");
  const edited = "const limit = 90;\nconsole.log(`CPU limit: ${limit}%`);\nprocess.exitCode = 3;\n";
  await writeFile(join(worktree, "deploy watch.mjs"), original);
  await writeFile(join(worktree, "next.mjs"), edited);
  const command = `"${process.execPath}" "./deploy watch.mjs"`;
  await workflowTool(surface, "armScript", {
    name: "Deploy watch",
    description: "Check the CPU limit during the deploy.",
    script: process.platform === "win32" ? command : `exec ${command}`,
    interval: 2,
    timeLimitSeconds: 30,
  });
  await surface.getByRole("button", { name: "Expand Background Work", exact: true }).click();
  const script = surface.locator("[data-agent-background-work] [data-script]");
  await script.locator(".agent-subagent-select").click();
  const view = page.locator(".editor-agent-view [data-agent-script]");
  const first = view.locator('[data-script-run="succeeded"]').filter({ hasText: "CPU limit: 85%" });
  await expect(first).toContainText("Same as armed");
  const latest = view.locator('[data-script-run="failed"]').filter({ hasText: "CPU limit: 90%" });
  await expect(latest).toContainText("Changed since armed");
  const code = view.locator("[data-script-source-text] [data-line]");
  const back = view.getByRole("button", { name: "Back to script", exact: true });
  async function inspect(opener: Locator, source: string, heading: string, output: string | null) {
    await opener.press("Enter");
    await expect(back).toBeFocused();
    await expect(view.getByRole("heading", { name: heading, exact: true })).toBeVisible();
    await expect(code).toHaveText(source.split("\n"));
    if (output !== null) {
      await expect(view.getByText("Captured at run start")).toBeVisible();
      await expect(view.getByRole("row", { name: `Output ${output}`, exact: true })).toBeVisible();
    }
    await page.keyboard.press("Enter");
    await expect(opener).toBeFocused();
  }

  await inspect(
    view.getByRole("button", { name: "Open deploy watch.mjs at arm time" }),
    original,
    "Source at arm time",
    null,
  );
  for (const [row, source, output] of [
    [latest, edited, "CPU limit: 90%"],
    [first, original, "CPU limit: 85%"],
  ] as const) {
    const started = row.getByRole("button", { name: /^Open run at / });
    const iso = await row.locator("time").getAttribute("datetime");
    const utc = `${new Date(iso!).toISOString().slice(0, 19).replace("T", " ")} UTC`;
    await expect(started).toHaveText(utc);
    await inspect(
      row.getByRole("button", { name: /deploy watch\.mjs/i }),
      source,
      `Run at ${utc}`,
      output,
    );
    await inspect(started, source, `Run at ${utc}`, output);
  }
});
