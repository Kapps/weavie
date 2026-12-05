import { expect, type Locator, type Page } from "@playwright/test";
import { untilStill } from "./agent-pane";

/** A table of `count` rows that each wrap over several lines. */
export function wrappedTable(count: number) {
  const note = "a long evidence sentence that wraps across lines ".repeat(3);
  return {
    columns: [
      { name: "Row", type: "text" },
      { name: "Note", type: "text" },
    ],
    rows: Array.from({ length: count }, (_, n) => [String(n), note]),
  };
}

/** The indices of the rows of table body `body` that show below its sticky heading. */
const shown = (body: Locator): Promise<number[]> =>
  body.evaluate((element) => {
    const top = element.querySelector(".agent-table-head")!.getBoundingClientRect().bottom;
    const bottom = element.getBoundingClientRect().bottom;
    return [...element.querySelectorAll<HTMLElement>(".agent-table-item")]
      .filter((item) => {
        const box = item.getBoundingClientRect();
        return box.bottom > top && box.top < bottom;
      })
      .map((item) => Number(item.dataset.index))
      .sort((a, b) => a - b);
  });

/** Turns one large wheel notch down then up over `body`; each moves the rows and keeps one that showed before. */
export async function expectNotchesPassNoRow(page: Page, body: Locator): Promise<void> {
  await body.hover();
  for (const notch of [2000, -2000]) {
    const before = await shown(body);
    await page.mouse.wheel(0, notch);
    await body.evaluate(untilStill);
    const after = await shown(body);
    expect(after).not.toEqual(before);
    if (notch > 0) expect(after[0]).toBeLessThanOrEqual(before.at(-1)!);
    else expect(after.at(-1)).toBeGreaterThanOrEqual(before[0]!);
  }
}
