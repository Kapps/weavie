import { describe, expect, it } from "vitest";
import { initialOptionIndex } from "./control-menu-initial";

const option = (id: string, unavailable: boolean) => ({ id, unavailable });

describe("a control menu's first highlight", () => {
  it("is the current value's row", () => {
    expect(initialOptionIndex([option("a", false), option("b", false)], "b")).toBe(1);
  });

  it("skips rows that can't be picked when no row is current", () => {
    expect(initialOptionIndex([option("a", true), option("b", false)], "")).toBe(1);
  });

  it("falls back to the first row when none can be picked", () => {
    expect(initialOptionIndex([option("a", true)], "")).toBe(0);
    expect(initialOptionIndex([], "")).toBe(0);
  });
});
