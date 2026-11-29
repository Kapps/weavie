import { describe, expect, it } from "vitest";
import { highlightLines } from "./highlight";

describe("highlightLines", () => {
  it("closes a token that runs across a line break and opens it again on the next line", () => {
    const lines = highlightLines("/* a\nb */\nlet c;", "x.ts");
    expect(lines).toHaveLength(3);
    expect(lines[0]).toBe('<span class="hljs-comment">/* a</span>');
    expect(lines[1]).toBe('<span class="hljs-comment">b */</span>');
    expect(lines[2]).toContain("hljs-keyword");
  });

  it("escapes a language it does not know", () => {
    expect(highlightLines("a < b\n&", "notes.unknown")).toEqual(["a &lt; b", "&amp;"]);
  });
});
