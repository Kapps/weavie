import type { Locator } from "@playwright/test";
import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { runCommand } from "../harness/actions";
import { expect, test } from "../harness/fixtures";

const heading = "One run each · same PR diff and prompt for both comparison runs";
const longMetric =
  "File dependencies listed in the wrong order during the review of the same pull request";
const comparison = {
  id: "comparison",
  title: "PR diff comparison",
  table: {
    columns: [heading, "Opus 5.5", "Fable 5.2"].map((name) => ({ name, type: "text" })),
    rows: [
      [longMetric, "5 of 46", "10 of 46"],
      ["Run time", "48 seconds", "53 seconds"],
    ],
  },
};

async function expectHeaderFits(block: Locator): Promise<void> {
  const fits = await block.locator(".agent-table-column").evaluateAll((columns) =>
    columns.every((column) => {
      const right = column.getBoundingClientRect().right;
      const label = column.querySelector(".agent-table-column-label")!;
      const sort = column.querySelector(".agent-table-sort")!;
      const filter = column.querySelector(".agent-table-filter-toggle")!;
      const sortIcon = sort.querySelector(".ui-icon");
      const labelRight = label.getBoundingClientRect().right;
      return (
        labelRight <= (sortIcon ?? filter).getBoundingClientRect().left + 1 &&
        sort.getBoundingClientRect().right <= filter.getBoundingClientRect().left + 1 &&
        filter.getBoundingClientRect().right <= right + 1
      );
    }),
  );
  expect(fits).toBe(true);
}

test("long headers and records fit in Reading, Sheet, and Inspector", async ({ page }) => {
  const surface = await createAcpSession(page, "table-views");
  await submitAcpDraft(surface, `block:codex:showBlock:${JSON.stringify(comparison)}`);
  const block = surface.locator(".agent-entry-block");
  await expect(block.locator(".agent-table-row")).toHaveCount(2);
  // The same table can appear at many widths in a pane, a dashboard, and an editor tab.
  await block.evaluate((element) => {
    element.style.maxWidth = "392px";
  });
  const sort = block.getByRole("button", { name: heading, exact: true });
  const cell = block.locator('[data-cell="0:0"]');
  const label = sort.locator(".agent-table-column-label");
  const height = (locator: Locator) =>
    locator.evaluate((element) => element.getBoundingClientRect().height);
  const selector = block.getByRole("group", { name: "Table view" });
  for (const name of ["Reading", "Sheet", "Inspector"]) {
    const button = selector.getByRole("button", { name, exact: true });
    await expect(button.locator("svg")).toBeVisible();
    await expect(button).toHaveText("");
    await expect(button).toHaveAttribute("title", `${name} View`);
  }
  await expect(block.getByRole("button", { name: "Reading", exact: true })).toHaveAttribute(
    "aria-pressed",
    "true",
  );
  await expectHeaderFits(block);
  await sort.click();
  await expectHeaderFits(block);
  expect(await cell.evaluate((element) => element.scrollWidth <= element.clientWidth)).toBe(true);
  const wrappedHeader = await height(label);
  const wrappedRow = await height(cell);
  // A disclosure is independent of the whole-row attachment gutter.
  await block.getByRole("button", { name: "Expand row 1", exact: true }).press("Enter");
  await expect(block.locator(".agent-table-details dd").first()).toHaveText(longMetric);
  await sort.click();
  await expect(block.getByRole("button", { name: "Collapse row 2", exact: true })).toHaveAttribute(
    "aria-expanded",
    "true",
  );
  await runCommand(page, "Table: Sheet View");
  await expect(block.getByRole("button", { name: "Sheet", exact: true })).toHaveAttribute(
    "aria-pressed",
    "true",
  );
  await expectHeaderFits(block);
  expect(await height(label)).toBeLessThan(wrappedHeader);
  expect(await height(block.locator('[data-cell="1:0"]'))).toBeLessThan(wrappedRow);
  await expect(block.locator(".agent-table-details dd").first()).toHaveText(longMetric);
  await block.getByRole("button", { name: "Inspector", exact: true }).click();
  await expect(block.locator(".agent-table-inspected dd").first()).toHaveText("Run time");
  await block.getByRole("button", { name: new RegExp(longMetric) }).press("Enter");
  await expect(block.locator(".agent-table-inspected dd")).toHaveText(comparison.table.rows[0]!);
  await expect(surface.locator(".agent-attachment-selection")).toHaveCount(0);

  await block.getByRole("button", { name: "Open", exact: true }).click();
  const tab = page.locator(".agent-blocks-tab .agent-table");
  await expect(tab.getByRole("button", { name: "Inspector", exact: true })).toHaveAttribute(
    "aria-pressed",
    "true",
  );
  await expect(tab.locator(".agent-table-inspected dd")).toHaveText(comparison.table.rows[0]!);
});

test("virtualized reading rows can scroll to and expand the last result", async ({ page }) => {
  const surface = await createAcpSession(page, "table-long-results");
  const rows = Array.from({ length: 180 }, (_, index) => [
    `Result ${index + 1}`,
    index % 2 ? "Short" : longMetric.repeat(4),
  ]);
  const table = {
    id: "records",
    title: "Results",
    table: {
      columns: [
        { name: heading.repeat(22), type: "text" },
        { name: "Message", type: "text" },
      ],
      rows,
    },
  };
  await submitAcpDraft(surface, `block:codex:showBlock:${JSON.stringify(table)}`);
  const block = surface.locator(".agent-table");
  await expect(block.locator(".agent-table-row").first()).toBeVisible();
  expect(await block.locator(".agent-table-row").count()).toBeLessThan(rows.length);
  const body = block.locator(".agent-table-body");
  await expect(async () => {
    await body.evaluate((element) => element.scrollTo({ top: element.scrollHeight }));
    await expect(block.getByRole("button", { name: "Expand row 180", exact: true })).toBeInViewport(
      { timeout: 500 },
    );
  }).toPass();
  await block.getByRole("button", { name: "Expand row 180", exact: true }).click();
  await expect(block.locator(".agent-table-details dd")).toHaveText(rows[179]!);
});
