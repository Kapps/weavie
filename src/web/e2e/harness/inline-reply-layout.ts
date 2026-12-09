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
