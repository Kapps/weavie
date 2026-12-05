import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import { expect, test } from "../harness/fixtures";

const url = "https://example.test/report";
const row = 4;
const replaceRow = `\x1b[${row};1H\x1b[2K`;

test.use({
  fakeScript: {
    steps: [
      { op: "waitFile", path: "{{WORKSPACE}}/.show-status" },
      { op: "print", text: `${replaceRow}Working on report` },
      { op: "waitFile", path: "{{WORKSPACE}}/.show-url" },
      { op: "print", text: `${replaceRow}${url}` },
      { op: "waitFile", path: "{{WORKSPACE}}/.clear-url" },
      { op: "print", text: `${replaceRow}Done` },
    ],
  },
});

test("a link printed under a stationary pointer becomes available until erased", async ({
  page,
  weavie,
}) => {
  const host = page.locator(
    '.terminal-surface[data-kind="terminal:claude"] .term-host:not(.hidden)',
  );
  const screen = host.locator(".xterm-screen");
  const pointer = host.locator(".xterm-cursor-pointer");
  const signal = (name: string) => writeFile(join(weavie.workspace, name), "");
  await expect(screen).toBeVisible();
  await signal(".show-status");
  const readRow = () =>
    screen.evaluate((element, row) => {
      const term = Object.values(window.__WEAVIE_TERMINALS__ ?? {}).find((t) =>
        t.element?.contains(element),
      );
      if (!term) return null;
      // ConPTY can clear a row by printing spaces. Both forms render as blank cells.
      const text = term.buffer.active
        .getLine(term.buffer.active.viewportY + row - 1)
        ?.translateToString(true)
        .replace(/ +$/, "");
      const box = element.getBoundingClientRect();
      return {
        text,
        x: box.left + (1.5 * box.width) / term.cols,
        y: box.top + ((row - 0.5) * box.height) / term.rows,
      };
    }, row);
  await expect.poll(readRow).toMatchObject({ text: "Working on report" });
  const cell = await readRow();
  if (!cell) throw new Error("The terminal row disappeared");
  await page.mouse.move(cell.x, cell.y);
  await expect(pointer).toHaveCount(0);

  await signal(".show-url");
  await expect(pointer).toHaveCount(1);
  await page.mouse.click(cell.x, cell.y, { button: "right" });
  await expect(page.getByText("Open in Weavie", { exact: true })).toBeVisible();
  await page.keyboard.press("Escape");
  await signal(".clear-url");
  await expect.poll(readRow).toMatchObject({ text: "Done" });
  await expect(pointer).toHaveCount(0);
});
