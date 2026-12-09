import type { Locator } from "@playwright/test";
import { expect } from "./fixtures";

/** Matches the actual editor showing this card, including a review section or walkthrough code block. */
export async function expectFullCodeWidth(card: Locator): Promise<void> {
  await expect
    .poll(() =>
      card.evaluate((article) => {
        const container = article.closest(".weavie-zone-cards")!.parentElement;
        const editor = window
          .__WEAVIE_MONACO__!.editor.getEditors()
          .find((candidate) => candidate.getContainerDomNode() === container)!;
        const { contentLeft, contentWidth, verticalScrollbarWidth } = editor.getLayoutInfo();
        const box = article.getBoundingClientRect();
        return Math.max(
          Math.abs(box.left - container!.getBoundingClientRect().left - contentLeft),
          Math.abs(box.width - (contentWidth - verticalScrollbarWidth)),
        );
      }),
    )
    .toBeLessThan(1);
}

/** The focused bottom edge stays usable even after the reply grows taller than its viewport. */
export async function expectOversizedReplyHandle(card: Locator, viewport: Locator): Promise<void> {
  const handle = card.getByRole("button", { name: "Resize Inline Reply" });
  const bounds = (await viewport.boundingBox())!;
  await handle.focus();
  for (let grown = 0; grown <= bounds.height; grown += 40)
    await card.page().keyboard.press("ArrowDown");
  await expect.poll(async () => (await card.boundingBox())!.height).toBeGreaterThan(bounds.height);
  await expect(handle).toBeFocused();
  await expect
    .poll(() =>
      handle.evaluate((el) => {
        const rect = el.getBoundingClientRect();
        return (
          document.elementFromPoint(rect.x + rect.width / 2, rect.top + 1) === el &&
          document.elementFromPoint(rect.x + rect.width / 2, rect.bottom - 1) === el
        );
      }),
    )
    .toBe(true);
}
