import { expect, type Locator } from "@playwright/test";

export async function expectCenteredInPaneHead(control: Locator): Promise<void> {
  const [above, below] = await control.evaluate((element) => {
    const head = element.closest(".pane-head")!.getBoundingClientRect();
    const box = element.getBoundingClientRect();
    return [box.top - head.top, head.bottom - box.bottom] as const;
  });
  expect(Math.min(above, below)).toBeGreaterThanOrEqual(0);
  expect(Math.abs(above - below)).toBeLessThanOrEqual(1);
}

/** Every icon, button and badge in `row` whose centre is more than half a pixel from the centre of `row` itself. */
export function offCentre(row: Locator): Promise<string[]> {
  return row.evaluate((root) => {
    const style = getComputedStyle(root);
    const inside = root.getBoundingClientRect();
    const top = inside.top + Number.parseFloat(style.borderTopWidth);
    const bottom = inside.bottom - Number.parseFloat(style.borderBottomWidth);
    return [...root.querySelectorAll("svg, button, .ui-badge, .ui-kbd, .ui-icon > *")].flatMap(
      (element) => {
        const box = element.getBoundingClientRect();
        const offset = (box.top + box.bottom - top - bottom) / 2;
        return box.height === 0 || Math.abs(offset) <= 0.5
          ? []
          : [`${offset.toFixed(2)}px ${element.localName}.${element.getAttribute("class")}`];
      },
    );
  });
}

/**
 * Every icon in `row` that pokes out of its button, or whose centre is more than half a pixel from the centre of
 * the capitals in the text beside it, as `"<offset>px <icon path> beside <text>"`.
 */
export function iconsOffText(row: Locator): Promise<string[]> {
  return row.evaluate(async (root) => {
    await document.fonts.ready;
    const canvas = document.createElement("canvas").getContext("2d")!;
    const describe = (element: Element): string => {
      const names: string[] = [];
      for (let e: Element | null = element; e !== null && names.length < 3; e = e.parentElement) {
        names.unshift(`${e.localName}.${e.getAttribute("class") ?? ""}`.replace(/\s+/g, "."));
      }
      return names.join(" > ");
    };
    const offenders: string[] = [];
    const icons = root.querySelectorAll(".ui-icon > *, .ui-icon-button > :not(.ui-icon), svg");
    for (const icon of new Set(icons)) {
      const box = icon.getBoundingClientRect();
      if (box.height === 0 || icon.parentElement?.closest("svg")) continue;
      const frame = icon.closest("button")?.getBoundingClientRect();
      if (frame !== undefined && (box.top < frame.top || box.bottom > frame.bottom)) {
        offenders.push(`outside its button: ${describe(icon)}`);
        continue;
      }
      // The nearest text on the icon's own line, searching outwards from the icon.
      let beside: { gap: number; top: number; node: Text } | null = null;
      for (let scope = icon.parentElement; scope && root.contains(scope) && !beside; ) {
        const texts = document.createTreeWalker(scope, NodeFilter.SHOW_TEXT);
        for (let node = texts.nextNode() as Text | null; node; node = texts.nextNode() as Text) {
          if (node.data.trim().replace("\u200b", "") === "" || icon.contains(node)) continue;
          const range = document.createRange();
          range.selectNodeContents(node);
          for (const line of range.getClientRects()) {
            const shared = Math.min(line.bottom, box.bottom) - Math.max(line.top, box.top);
            const gap = Math.max(0, line.left - box.right, box.left - line.right);
            if (line.width === 0 || shared < Math.min(line.height, box.height) / 2) continue;
            if (beside === null || gap < beside.gap) beside = { gap, top: line.top, node };
          }
        }
        scope = scope.parentElement;
      }
      if (beside === null) continue;
      const style = getComputedStyle(beside.node.parentElement!);
      const size = Number.parseFloat(style.fontSize);
      const face = `${style.fontStyle} ${style.fontWeight} SIZE ${style.fontFamily}`;
      canvas.font = face.replace("SIZE", style.fontSize);
      const baseline = beside.top + Math.round(canvas.measureText("H").fontBoundingBoxAscent);
      // Measured large, since the canvas rounds a small glyph's height to whole pixels.
      canvas.font = face.replace("SIZE", "1000px");
      const capital = (canvas.measureText("H").actualBoundingBoxAscent / 1000) * size;
      const offset = (box.top + box.bottom) / 2 - (baseline - capital / 2);
      if (Math.abs(offset) > 0.5) {
        offenders.push(
          `${offset.toFixed(2)}px ${describe(icon)} beside "${beside.node.data.trim().slice(0, 24)}"`,
        );
      }
    }
    return offenders;
  });
}
