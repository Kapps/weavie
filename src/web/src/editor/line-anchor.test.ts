import { describe, expect, it } from "vitest";
import { diffLines, mapFirstLine, mapLine } from "./line-anchor";

describe("line anchors", () => {
  it("map a span a rewrite replaced onto all of its replacement", () => {
    const copy = "head\nfn a() {\n  one;\n  two;\n}\ntail";
    const live = "head\nfn a() {\n  uno;\n  dos;\n  tres;\n}\ntail";
    const changes = diffLines(copy, live);
    expect(mapFirstLine(changes, 3)).toBe(3);
    expect(mapLine(changes, 4).afterLine).toBe(5);
    expect(mapFirstLine(changes, 6)).toBe(7);
  });
});
