import { readFile, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { createAcpSession, reloadAcpProviders, submitAcpDraft } from "../harness/acp-session";
import { expect, test } from "../harness/fixtures";
import { fakeAcpProgram } from "../harness/test-programs";
import { workflowTool } from "../harness/workflows";

test.skip(process.platform === "win32", "The script reads the connector's JSON with sed.");

const table = {
  id: "echo",
  title: "Echo",
  table: { columns: [{ name: "value", type: "text" }], rows: [["waiting"]] },
};

const script = [
  `weavie call callConnector '{"tool":"mcp__fake__echo","arguments":{"text":"pong-42"},"timeLimitSeconds":30}'`,
  `sed -n 's/.*\\(pong-[0-9]*\\).*/{"id":"echo","append":{"rows":[["\\1"]],"keep":10}}/p'`,
  "weavie call updateBlock -",
].join(" | ");

test("a script pipes a connector call into a block, and its tab shows what the call spent", async ({
  page,
  weavie,
}) => {
  const registryPath = join(weavie.home, ".weavie", "acp", "custom.json");
  const state = join(weavie.home, "connector-state.json");
  await writeFile(state, JSON.stringify({ mode: "ok" }));
  const registry = JSON.parse(await readFile(registryPath, "utf8"));
  registry.agents.push({
    id: "fake-connector",
    name: "Fake connector helper",
    command: fakeAcpProgram.command,
    args: [...fakeAcpProgram.args, "connector", state],
    env: {},
  });
  await writeFile(registryPath, JSON.stringify(registry));
  await reloadAcpProviders(page);

  const surface = await createAcpSession(page, "script-connector");
  await workflowTool(surface, "setSetting", {
    key: "inference.defaultProvider",
    value: "fake-connector",
  });
  await workflowTool(surface, "setSetting", { key: "inference.model", value: "haiku" });
  await submitAcpDraft(surface, `block:claude:showBlock:${JSON.stringify(table)}`);
  const cells = surface.locator(
    ".agent-entry-block .agent-table-row .agent-table-cell:nth-of-type(2)",
  );
  await expect(cells).toHaveText(["waiting"]);

  await workflowTool(surface, "armScript", {
    name: "echo",
    description: "Echoes through the fake connector",
    script,
    interval: "once",
    timeLimitSeconds: 60,
  });
  await expect(cells).toHaveText(["waiting", "pong-42"]);
  expect(await readFile(join(weavie.home, "connector.log"), "utf8")).toContain(
    "prompt s1 model=haiku",
  );

  await surface.getByRole("button", { name: "Expand Background Work", exact: true }).click();
  const row = surface.locator("[data-agent-background-work] [data-script]");
  await expect(row).toHaveAttribute("data-state", "done");
  await row.locator(".agent-subagent-select").click();
  const view = page.locator(".editor-agent-view [data-agent-script]");
  const run = view.locator('[data-script-run="succeeded"]');
  await run.getByRole("button", { name: /^Open run at / }).click();
  const spent = "2 in · 27.5k cached · 73 out · $0.0003";
  const fact = (header: string) =>
    view
      .getByRole("row")
      .filter({ has: page.locator("th", { hasText: header }) })
      .getByRole("cell");
  await expect(fact("Usage")).toContainText(spent);
  await expect(fact("callConnector")).toHaveText(new RegExp(`^ok · \\d+ ms · ${literal(spent)}$`));
  await expect(fact("updateBlock")).toHaveText(/^ok · \d+ ms$/);
});

const literal = (text: string) => text.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
