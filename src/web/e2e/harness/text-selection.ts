import type { Locator, Page } from "@playwright/test";

type Point = [x: number, y: number];

/** The box around the words in `element`, which its own box can reach past. */
export function wordsBox(element: Locator): Promise<DOMRect> {
  return element.evaluate((node) => {
    const words = document.createRange();
    words.selectNodeContents(node);
    return words.getBoundingClientRect().toJSON();
  });
}

/** Drags the mouse from one point to another, as a user highlighting text does. */
export async function drag(page: Page, from: Point, to: Point): Promise<void> {
  await page.mouse.move(...from);
  await page.mouse.down();
  await page.mouse.move(...to, { steps: 8 });
  await page.mouse.up();
}
