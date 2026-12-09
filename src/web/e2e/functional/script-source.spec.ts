import { rename, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { createAcpSession } from "../harness/acp-session";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { workflowTool } from "../harness/workflows";

test("a workspace launcher's retained runs open the source captured before each run", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "deploy-watch");
  const file = join(sessionWorktrees(weavie.workspace)[0]!, "deploy watch.mjs");
  const original = "const limit = 85;\nconsole.log(`CPU limit: ${limit}%`);\n";
  const edited = "const limit = 90;\nconsole.log(`CPU limit: ${limit}%`);\nprocess.exitCode = 3;\n";
  await writeFile(file, original);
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
  const first = view
    .locator('[data-script-run="succeeded"]')
    .filter({ hasText: "CPU limit: 85%" })
    .first();
  await expect(first).toContainText("Same as armed");

  await writeFile(`${file}.next`, edited);
  await rename(`${file}.next`, file);
  const latest = view.locator('[data-script-run="failed"]').filter({ hasText: "CPU limit: 90%" });
  await expect(latest).toContainText("Changed since armed");
  const code = view.locator("[data-script-source-text] [data-line]");
  const back = view.getByRole("button", { name: "Back to script", exact: true });
  await view.getByRole("button", { name: "Open deploy watch.mjs at arm time" }).click();
  await expect(code).toHaveText(original.split("\n"));
  await back.click();

  await latest.getByRole("button", { name: /deploy watch\.mjs/i }).click();
  await expect(view).toContainText("Captured at run start");
  await expect(code).toHaveText(edited.split("\n"));

  await back.click();
  await first.getByRole("button", { name: /deploy watch\.mjs/i }).click();
  await expect(code).toHaveText(original.split("\n"));
  await expect(view).toContainText("CPU limit: 85%");
});
