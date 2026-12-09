import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { expect, test } from "../harness/fixtures";
import { workflowTool } from "../harness/workflows";

const table = {
  id: "ticks",
  title: "Ticks",
  table: { columns: [{ name: "tick", type: "text" }], rows: [["armed"]] },
};

// Double-quoted with escaped quotes, which /bin/sh and cmd both pass to the CLI as the same JSON.
const appendTick =
  'weavie call updateBlock "{\\"id\\":\\"ticks\\",\\"append\\":{\\"rows\\":[[\\"tick\\"]],\\"keep\\":50}}"';

test("an armed script changes a block with no turn, and its row and tab follow it until Stop", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "script-live-block");
  await submitAcpDraft(surface, `block:claude:showBlock:${JSON.stringify(table)}`);
  const block = surface.locator(".agent-entry-block");
  const cells = block.locator(".agent-table-row .agent-table-cell:nth-of-type(2)");
  await expect(cells).toHaveText(["armed"]);

  await workflowTool(surface, "armScript", {
    name: "ticker",
    description: "Appends a tick every second",
    script: appendTick,
    interval: 1,
    timeLimitSeconds: 30,
  });
  const prompts = surface.locator(".agent-entry-message.agent-tone-user");
  const replies = surface.locator(".agent-entry-message.agent-tone-assistant");
  const turns = { prompts: await prompts.count(), replies: await replies.count() };

  // Two runs, one second apart, each change the block in place.
  await expect(cells).toHaveText(["armed", "tick", "tick"], { timeout: 15_000 });
  await expect(surface.locator(".agent-entry-block")).toHaveCount(1);
  expect({ prompts: await prompts.count(), replies: await replies.count() }).toEqual(turns);

  await surface.getByRole("button", { name: "Expand Background Work", exact: true }).click();
  const row = surface.locator("[data-agent-background-work] [data-script]");
  await expect(row).toHaveCount(1);
  await expect(row).toContainText("ticker");
  await expect(row).toContainText("every 1s");
  await row.locator(".agent-subagent-select").click();

  await expect(page.locator(".editor-tab.active")).toContainText("Script · ticker");
  const view = page.locator(".editor-agent-view [data-agent-script]");
  await expect(view).toContainText("Appends a tick every second");
  await expect(view.locator("[data-script-text]")).toHaveText(appendTick);
  const succeeded = view.locator('[data-script-run="succeeded"]').first();
  await expect(succeeded.getByRole("cell").nth(1)).toHaveText("0");
  await succeeded.getByRole("button", { name: /^Open run at / }).click();
  await expect(view.getByRole("row", { name: /^Result / })).toContainText("succeeded");
  await expect(view.getByRole("row", { name: /^updateBlock / })).toContainText("ok");
  await expect(view.getByRole("row", { name: /^Output / })).toContainText(
    "Block 'ticks' is updated",
  );

  await row.getByRole("button", { name: "Stop ticker", exact: true }).click();
  await expect(row).toHaveAttribute("data-state", "stopped");
  await expect(row.getByRole("button", { name: "Stop ticker", exact: true })).toHaveAttribute(
    "aria-disabled",
    "true",
  );
  await expect(view).toHaveAttribute("data-state", "stopped");
  await expect(view.locator(".agent-entry-status")).toHaveText("stopped");
  expect({ prompts: await prompts.count(), replies: await replies.count() }).toEqual(turns);
});
