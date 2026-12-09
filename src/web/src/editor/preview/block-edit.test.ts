import { describe, expect, it } from "vitest";
import { gapInsertion, isBareMarker, nextListMarker, relocate, sourceOffset } from "./block-edit";

describe("relocate", () => {
  it("follows a uniquely identifiable block through a move", () => {
    expect(relocate(["a", "b", "x", "x"], ["x", "x", "a", "b"], ["a", "b"], 0)).toBe(2);
  });

  it("follows the surviving occurrence, and closes the one that was replaced", () => {
    const before = ["Desktop", "Pending", "Mobile", "Pending"];
    const after = ["Rollout", "Desktop", "Approved", "Mobile", "Pending"];
    expect(relocate(before, after, ["Pending"], 1)).toBeUndefined();
    expect(relocate(before, after, ["Pending"], 3)).toBe(4);
  });

  it("closes when an outside edit splits the open multiline block", () => {
    const before = ["Desktop", "a", "b", "Mobile", "a", "b"];
    const after = ["Desktop", "a", "new", "b", "Mobile", "a", "b"];
    expect(relocate(before, after, ["a", "b"], 1)).toBeUndefined();
  });

  it("closes either identical neighbor when a deletion could have removed either one", () => {
    const before = ["Tasks", "- Pending", "- Pending", "End"];
    const after = ["Tasks", "- Pending", "End"];
    expect(relocate(before, after, ["- Pending"], 1)).toBeUndefined();
    expect(relocate(before, after, ["- Pending"], 2)).toBeUndefined();
  });

  it("reports a block whose text is gone", () => {
    expect(relocate(["a", "b"], ["a", "c"], ["b"], 1)).toBeUndefined();
  });
});

describe("sourceOffset", () => {
  it("maps a rendered caret past the markup rendering removed", () => {
    expect(sourceOffset("some **bold** text", "some bo")).toBe("some **bo".length);
    expect(sourceOffset("## Title", "Ti")).toBe("## Ti".length);
    expect(sourceOffset("- [ ] item", "it")).toBe("- [ ] it".length);
  });
});

describe("list markers", () => {
  it("continues a list with the same bullet, the next number, and an unchecked box", () => {
    expect(nextListMarker("  * nested")).toBe("  * ");
    expect(nextListMarker("9. nine")).toBe("10. ");
    expect(nextListMarker("> - quoted")).toBe("> - ");
    expect(nextListMarker("- [x] done")).toBe("- [ ] ");
  });

  it("recognizes a marker with nothing after it", () => {
    expect(isBareMarker("- [ ] ")).toBe(true);
    expect(isBareMarker("1. ")).toBe(true);
    expect(isBareMarker("- text")).toBe(false);
    expect(isBareMarker("")).toBe(false);
  });
});

describe("gapInsertion", () => {
  const apply = (lines: string[], after: number): string[] => {
    const { at, insert, line } = gapInsertion(lines, after);
    const next = [...lines];
    next.splice(at, 0, ...insert);
    next[line] = "NEW";
    return next;
  };

  it("gives a new block its own line with blank neighbors", () => {
    expect(apply(["a", "", "b"], 1)).toEqual(["a", "", "NEW", "", "b"]);
    expect(apply(["# a", "b"], 1)).toEqual(["# a", "", "NEW", "", "b"]);
    expect(apply(["a"], 1)).toEqual(["a", "", "NEW"]);
    expect(apply(["a", ""], 1)).toEqual(["a", "", "NEW"]);
    expect(apply([""], 0)).toEqual(["NEW"]);
  });
});
