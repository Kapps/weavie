import type { Locator, Page } from "@playwright/test";
import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { runCommand } from "../harness/actions";
import { expect, test } from "../harness/fixtures";

const columns = ["Name", "Notes"].map((name) => ({ name, type: "text" }));
const records = Array.from({ length: 102 }, (_, i) => [
  `Record ${i + 1}`,
  "A longer entry for reading at a narrow width. ".repeat((i % 3) + 1),
]);
const longNotes = "The record contains a long multiline review. ".repeat(40);

async function showTable(page: Page, title: string, rows: string[][]) {
  const surface = await createAcpSession(page, title);
  await submitAcpDraft(
    surface,
    `block:codex:showBlock:${JSON.stringify({ id: "records", title, table: { columns, rows } })}`,
  );
  const block = surface.locator(".agent-table");
  await expect(block.locator(".agent-table-row").first()).toBeVisible();
  return { surface, block };
}

async function openTableTab(surface: Locator) {
  await surface
    .locator(".agent-entry-block")
    .getByRole("button", { name: "Open", exact: true })
    .click();
  return surface.page().locator(".agent-blocks-tab .agent-table");
}

async function filterName(block: Locator, phrase: string) {
  await block.getByRole("button", { name: "Filter Name", exact: true }).click();
  await block.page().getByRole("searchbox", { name: "Name contains" }).fill(phrase);
  await block.page().keyboard.press("Escape");
}

function firstVisible(block: Locator): Promise<number> {
  return block.locator(".agent-table-body").evaluate((body) => {
    const top = body.querySelector(".agent-table-head")!.getBoundingClientRect().bottom;
    const item = [...body.querySelectorAll<HTMLElement>("[data-index]")].find(
      (row) => row.getBoundingClientRect().bottom > top + 0.01,
    );
    return Number(item?.dataset.index);
  });
}

test("live appends retain the same duplicate record and replacements retire it", async ({
  page,
}) => {
  const rows = [
    ["Old", ""],
    ["Same", "Duplicate"],
    ["Same", "Duplicate"],
    ["Last", ""],
  ];
  const { surface } = await showTable(page, "table-live-record", rows);
  // New prompts scroll the original card offscreen. Keep reading the live table in its editor tab.
  const block = await openTableTab(surface);
  await block.getByRole("button", { name: "Expand row 3", exact: true }).click();
  await block.getByRole("button", { name: "Inspector", exact: true }).click();
  await block.locator(".agent-table-record").nth(2).click();
  const send = async (update: object) =>
    submitAcpDraft(
      surface,
      `block:codex:updateBlock:${JSON.stringify({ id: "records", ...update })}`,
    );
  await send({ append: { rows: [["Newest", ""]], keep: 4 } });
  await expect(block.locator(".agent-table-record").last()).toContainText("Newest");
  await expect(block.locator(".agent-table-record").nth(1)).toHaveAttribute("aria-pressed", "true");
  await block.getByRole("button", { name: "Reading", exact: true }).click();
  await expect(block.getByRole("button", { name: "Collapse row 2", exact: true })).toBeVisible();
  await send({ table: { columns, rows: [["Replacement", ""], ...rows] } });
  await expect(block.locator(".agent-table-row").first()).toContainText("Replacement");
  await expect(block.locator(".agent-table-details")).toHaveCount(0);
  await block.getByRole("button", { name: "Inspector", exact: true }).click();
  await expect(block.locator(".agent-table-inspected")).toContainText("Replacement");
});

test("a table selection stays open until its own view scrolls", async ({ page }) => {
  const { surface, block } = await showTable(page, "table-selection-scroll", records);
  const tab = await openTableTab(surface);
  await tab.locator('[data-cell="0:0"]').click();
  const toolbar = page.getByRole("toolbar", { name: "Selection actions" });
  await expect(toolbar).toBeVisible();

  const scrollPage = async (view: Locator) => {
    await view.locator(".agent-table-body").evaluate(
      (body) =>
        new Promise<void>((scrolled) => {
          body.addEventListener("scroll", () => scrolled(), { once: true });
          body.scrollBy(0, body.clientHeight);
        }),
    );
    await expect.poll(() => firstVisible(view)).toBeGreaterThan(0);
  };
  await scrollPage(block);
  await expect(toolbar).toBeVisible();
  await scrollPage(tab);
  await expect(toolbar).toBeHidden();
});

test("view switches anchor a record and the row-details command reveals its target", async ({
  page,
}) => {
  const { block } = await showTable(page, "table-navigation", records);
  await block.getByRole("button", { name: "Sheet", exact: true }).click();
  const body = block.locator(".agent-table-body");
  await body.evaluate((el) => {
    el.scrollTop = 1280;
  });
  await expect.poll(() => firstVisible(block)).toBeGreaterThan(10);
  const index = await firstVisible(block);
  await runCommand(page, "Show Table Row Details");
  await expect(
    block.getByRole("button", { name: `Collapse row ${index + 1}`, exact: true }),
  ).toBeInViewport();
  await block.getByRole("button", { name: `Collapse row ${index + 1}`, exact: true }).click();
  await body.evaluate((el) => {
    el.scrollTop = 1820;
  });
  await expect.poll(() => firstVisible(block)).toBeGreaterThan(index);
  const anchor = await firstVisible(block);
  await block.getByRole("button", { name: "Reading", exact: true }).click();
  await expect.poll(() => firstVisible(block)).toBe(anchor);
  await runCommand(page, "Show Table Row Details");
  await expect(
    block.getByRole("button", { name: `Collapse row ${index + 1}`, exact: true }),
  ).toBeInViewport();
  await expect.poll(() => firstVisible(block)).toBe(index);
});

test("Inspector shows active filters, clears empty results and preserves the grid's frame", async ({
  page,
}) => {
  const { block } = await showTable(page, "table-filter-state", records);
  const mode = (name: string) => block.getByRole("button", { name, exact: true }).click();
  await mode("Sheet");
  const height = () =>
    block.locator(".agent-table-body").evaluate((el) => el.getBoundingClientRect().height);
  const unfiltered = await height();
  await filterName(block, "Record 102");
  await expect(block.locator(".agent-table-row")).toHaveCount(1);
  await mode("Inspector");
  await expect(block.locator(".agent-table-filter-summary")).toContainText(
    '1 of 102 rows · Name contains "Record 102"',
  );
  await mode("Sheet");
  expect(await height()).toBe(unfiltered);
  await filterName(block, "absent");
  await mode("Inspector");
  await expect(block.locator(".agent-table-inspected")).toHaveText("No matching rows");
  await expect(block.locator(".agent-table-filter-summary")).toContainText("0 of 102 rows");
  await block.getByRole("button", { name: "Clear filters", exact: true }).press("Enter");
  await expect(block.locator(".agent-table-filter-summary")).toHaveCount(0);
  await expect(block.locator(".agent-table-inspected")).toContainText("Record 1");
  await expect(block.getByRole("button", { name: "Inspector", exact: true })).toBeFocused();
  await mode("Reading");
  await filterName(block, "Record 50");
  await mode("Inspector");
  await runCommand(page, "Clear Table Filters");
  await expect(block.locator(".agent-table-filter-summary")).toHaveCount(0);
  await expect(block.locator(".agent-table-inspected")).toContainText("Record 1");
});

test("a filtered grid keeps its frame through rolling turnover and releases it on replacement", async ({
  page,
}) => {
  const tall = Array.from({ length: 30 }, (_, i) => `Line ${i + 1}`).join("\n");
  const { surface } = await showTable(page, "live-filter-frame", [
    ["Short", "A single line"],
    ["Tall", tall],
  ]);
  const block = await openTableTab(surface);
  const body = block.locator(".agent-table-body");
  const height = () => body.evaluate((el) => el.getBoundingClientRect().height);
  // The frame's cap follows the tab's height.
  const cap = await body.evaluate((el) => parseFloat(getComputedStyle(el).maxHeight));
  const mode = (name: string) => block.getByRole("button", { name, exact: true }).click();
  const update = (change: object) =>
    submitAcpDraft(
      surface,
      `block:codex:updateBlock:${JSON.stringify({ id: "records", ...change })}`,
    );
  const append = (row: string[], keep: number) => update({ append: { rows: [row], keep } });
  const replace = (rows: string[][]) => update({ table: { columns, rows } });
  const matches = block.locator(".agent-table-filter-summary");
  const row = block.locator(".agent-table-row");
  await expect.poll(height).toBeCloseTo(cap, 1);
  await filterName(block, "Short");
  await expect(row).toHaveCount(1);
  await expect.poll(height).toBeCloseTo(cap, 1);
  await mode("Inspector");
  await append(["New", "New row"], 3);
  await expect(matches).toContainText("1 of 3 rows");
  await mode("Reading");
  await expect(row).toHaveCount(1);
  await expect.poll(height).toBeCloseTo(cap, 1);

  await filterName(block, "");
  await replace([
    ["Tall", tall],
    ["Short", "Replaced"],
  ]);
  await expect(row.last()).toContainText("Replaced");
  await expect.poll(height).toBeCloseTo(cap, 1);
  await filterName(block, "Short");
  await expect(row).toHaveCount(1);
  await expect.poll(height).toBeCloseTo(cap, 1);
  await mode("Inspector");
  await append(["Short 2", "A single line"], 2);
  await expect(matches).toContainText("2 of 2 rows");
  await append(["Tall 2", tall], 2);
  await expect(matches).toContainText("1 of 2 rows");
  await mode("Reading");
  await expect(row).toHaveText(/Short 2/);
  await expect.poll(height).toBeCloseTo(cap, 1);

  await mode("Inspector");
  await replace([
    ["Short replacement", "First"],
    ["Tiny", "Second"],
  ]);
  await expect(block.locator(".agent-table-inspected")).toContainText("Short replacement");
  await append(["Short final", "Last"], 2);
  await expect(block.locator(".agent-table-inspected")).toContainText("Short final");
  await mode("Reading");
  await expect(row).toHaveText(/Short final/);
  await expect.poll(height).toBeLessThan(cap);
});

test("choosing another record starts at its first field", async ({ page }) => {
  const { block } = await showTable(page, "table-inspector-scroll", [
    ["First", longNotes],
    ["Second", longNotes],
  ]);
  await block.getByRole("button", { name: "Inspector", exact: true }).click();
  const details = block.locator(".agent-table-inspected");
  expect(
    await details.evaluate((el) => {
      el.scrollTop = 800;
      return el.scrollTop;
    }),
  ).toBeGreaterThan(0);
  await block.locator(".agent-table-record").nth(1).click();
  await expect(details.locator("dd").first()).toHaveText("Second");
  expect(await details.evaluate((el) => el.scrollTop)).toBe(0);
});

test("Sheet's scalar columns expose complete timestamps and numbers in a narrow pane", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "table-scalar-width");
  const table = {
    columns: ["Start", "End", "Queued", "Count", "Total"].map((name, i) => ({
      name,
      type: i < 3 ? "time" : "number",
    })),
    rows: [
      [0, 0, 0, 1, 2],
      [1796019301000, 1796019301000, 1796019301000, -1234567890123, -9876543210987],
    ],
  };
  await submitAcpDraft(
    surface,
    `block:codex:showBlock:${JSON.stringify({ id: "scalar", title: "Timings", table })}`,
  );
  const block = surface.locator(".agent-table");
  await block.evaluate((el) => {
    el.style.maxWidth = "400px";
  });
  await block.getByRole("button", { name: "Sheet", exact: true }).click();
  await expect(block.locator(".agent-table-cell")).toHaveCount(10);
  expect(
    await block.locator(".agent-table-body").evaluate((el) => el.scrollWidth > el.clientWidth),
  ).toBe(true);
  expect(
    await block
      .locator(".agent-table-cell")
      .evaluateAll((cells) => cells.every((cell) => cell.scrollWidth <= cell.clientWidth)),
  ).toBe(true);
});
