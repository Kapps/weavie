import type { VirtualItem, Virtualizer } from "@tanstack/solid-virtual";
import { describe, expect, it } from "vitest";
import { createReadingAnchor } from "./AgentPaneAnchor";

// Two rendered rows stacked from the bottom; neither measurement differs from its estimate.
function rows(): VirtualItem[] {
  return [
    { index: 0, key: "newest", start: 0, size: 100, end: 100, lane: 0 },
    { index: 1, key: "older", start: 100, size: 100, end: 200, lane: 0 },
  ];
}

function anchored(items: VirtualItem[]) {
  const connected = { isConnected: true } as HTMLDivElement;
  const virtualizer = {
    elementsCache: new Map(items.map((item) => [String(item.key), connected])),
    getVirtualItemForOffset: (offset: number) =>
      items.find((item) => item.start <= offset && offset < item.end),
    getVirtualItems: () => items,
  } as unknown as Virtualizer<HTMLDivElement, HTMLDivElement>;
  return createReadingAnchor(
    () => virtualizer,
    (id) => items.find((item) => item.key === id),
    (row) => Math.min(row.end - 30, items.at(-1)!.end - 60),
  );
}

describe("reading anchor", () => {
  it("keeps a jumped row on its start line when older history makes the line reachable", () => {
    const items = rows();
    const anchor = anchored(items);
    anchor.hold(items[1]!, 140, true);
    expect(anchor.target()).toBe(140);
    items.push({ index: 2, key: "oldest", start: 200, size: 100, end: 300, lane: 0 });
    expect(anchor.target()).toBe(170);
  });

  it("counts a row measured at exactly its estimate as measured", () => {
    const items = rows();
    const anchor = anchored(items);
    expect(anchor.measuredThrough(1)).toBe(false);
    anchor.noteMeasured("newest");
    expect(anchor.measuredThrough(0)).toBe(true);
    expect(anchor.measuredThrough(1)).toBe(false);
    anchor.noteMeasured("older");
    expect(anchor.measuredThrough(1)).toBe(true);
    anchor.forget("older");
    expect(anchor.measuredThrough(1)).toBe(false);
  });

  it("absorbs a shown row's first measurement and keeps a measured row's growth", () => {
    const items = rows();
    const anchor = anchored(items);
    anchor.pick(120, 60);
    items[0] = { ...items[0]!, size: 140, end: 140 };
    items[1] = { ...items[1]!, start: 140, end: 240 };
    anchor.noteMeasured("newest");
    expect(anchor.target()).toBe(120);
    items[0] = { ...items[0]!, size: 180, end: 180 };
    items[1] = { ...items[1]!, start: 180, end: 280 };
    expect(anchor.target()).toBe(160);
  });
});
