import { describe, expect, it } from "vitest";
import {
  collectTests,
  innermostHitAt,
  ruleForPath,
  type SymbolNode,
  smallestTests,
  type TestHit,
  testRunTargetAt,
} from "./test-match";
import type { TestRule } from "./test-profile";

const RANGE = { startLineNumber: 1, startColumn: 1, endLineNumber: 1, endColumn: 1 };

function node(name: string, children?: SymbolNode[]): SymbolNode {
  return children === undefined
    ? { name, range: RANGE, selectionRange: RANGE }
    : { name, range: RANGE, selectionRange: RANGE, children };
}

function rule(over: Partial<TestRule>): TestRule {
  return { glob: "*", symbol: "x", runOne: "o", runFile: "f", nameSeparator: " ", ...over };
}

const noHeader = (): string => "";

describe("collectTests", () => {
  it("composes nested describe/it names (tsserver shape)", () => {
    // The shape captured from tsserver's navtree: describe/it/test call expressions as named nested symbols.
    const symbols = [
      node("describe('math') callback", [
        node("it('adds') callback"),
        node("test('subtracts') callback"),
        node("describe('nested') callback", [node("it('multiplies') callback")]),
      ]),
    ];
    const r = rule({
      symbol: "^(?:describe|it|test)\\((?:'|\")(.+?)(?:'|\")",
      nameSeparator: " > ",
    });
    const names = collectTests(symbols, r, noHeader).map((h) => h.name);
    expect(names).toEqual([
      "math",
      "math > adds",
      "math > subtracts",
      "math > nested",
      "math > nested > multiplies",
    ]);
  });

  it("selects TestXxx functions and ignores helpers (gopls shape)", () => {
    const symbols = [node("TestAdds"), node("TestSubtracts"), node("helper")];
    const names = collectTests(symbols, rule({ symbol: "^(Test\\w+)" }), noHeader).map(
      (h) => h.name,
    );
    expect(names).toEqual(["TestAdds", "TestSubtracts"]);
  });

  it("uses the header slice to select attribute-based tests (csharp-ls shape)", () => {
    // csharp-ls includes attribute lines in a method symbol's range; the header slice is that region.
    const headers: Record<string, string> = {
      "Adds()": "\t[Fact]\n\tpublic void ",
      "Subtracts(int x)": "\n\t[Theory]\n\t[InlineData(1)]\n\tpublic void ",
      "NotATest()": "\n\tpublic void ",
    };
    const symbols = [node("Adds()"), node("Subtracts(int x)"), node("NotATest()")];
    const r = rule({ symbol: "^(\\w+)\\(", header: "\\[(Fact|Theory)\\b" });
    const names = collectTests(symbols, r, (n) => headers[n.name] ?? "").map((h) => h.name);
    expect(names).toEqual(["Adds", "Subtracts"]);
  });

  it("composes pytest class and method selectors as a -k expression", () => {
    const symbols = [node("TestMath", [node("test_adds"), node("helper")]), node("test_plain")];
    const r = rule({ symbol: "^(Test\\w*|test_\\w+)$", nameSeparator: " and " });

    expect(collectTests(symbols, r, noHeader).map((h) => h.name)).toEqual([
      "TestMath",
      "TestMath and test_adds",
      "test_plain",
    ]);
  });

  it("selects Rust test attributes, including namespaced async test attributes", () => {
    const symbols = [node("adds"), node("async_adds"), node("helper")];
    const headers: Record<string, string> = {
      adds: "#[test]\nfn ",
      async_adds: '#[tokio::test(flavor = "multi_thread")]\nasync fn ',
      helper: "fn ",
    };
    const r = rule({
      symbol: "^(\\w+)$",
      header: "#\\[(?:\\w+::)*test(?:\\s*\\([^\\]]*\\))?\\]",
    });

    expect(collectTests(symbols, r, (n) => headers[n.name] ?? "").map((h) => h.name)).toEqual([
      "adds",
      "async_adds",
    ]);
  });

  it("falls back to the whole symbol name when the regex has no capture group", () => {
    const names = collectTests([node("TestAdds")], rule({ symbol: "^Test\\w+" }), noHeader).map(
      (h) => h.name,
    );
    expect(names).toEqual(["TestAdds"]);
  });
});

describe("innermostHitAt", () => {
  // tsserver/tsgo shape: each test's fullRange spans its `() => {}` body, starting past the it()/describe() name.
  const hit = (name: string, sl: number, sc: number, el: number, ec: number): TestHit => {
    const r = { startLineNumber: sl, startColumn: sc, endLineNumber: el, endColumn: ec };
    return { name, range: r, fullRange: r };
  };
  // describe "outer" [L4→16], with two nested it()s [L5→9] and [L11→15]; ranges start at col 35 (the callback).
  const hits = [
    hit("outer", 4, 35, 16, 4),
    hit("outer inner-a", 5, 35, 9, 4),
    hit("outer inner-b", 11, 35, 15, 4),
  ];
  const nameAt = (line: number, column: number): string | undefined =>
    innermostHitAt(hits, { lineNumber: line, column })?.name;

  it("selects the test from its own name line, left of the callback's start column", () => {
    expect(nameAt(5, 10)).toBe("outer inner-a");
  });

  it("selects the inner test from inside its body", () => {
    expect(nameAt(6, 8)).toBe("outer inner-a");
  });

  it("selects the enclosing describe from its name line", () => {
    expect(nameAt(4, 15)).toBe("outer");
  });

  it("falls back to the enclosing block in the gap between siblings", () => {
    expect(nameAt(10, 1)).toBe("outer");
  });

  it("returns undefined when the cursor is in no test block", () => {
    expect(nameAt(20, 1)).toBeUndefined();
  });

  it("keeps only the tests that hold no other test", () => {
    expect(smallestTests(hits).map((test) => test.name)).toEqual([
      "outer inner-a",
      "outer inner-b",
    ]);
  });

  it("declines a file fallback when the runner cannot target the file", () => {
    const position = { lineNumber: 20, column: 1 };

    expect(testRunTargetAt(hits, position, undefined)).toBeUndefined();
    expect(testRunTargetAt(hits, position, "run-file")).toBe("file");
  });
});

describe("ruleForPath", () => {
  const rules = [rule({ glob: "**/*.test.ts" })];

  it("matches a Windows file whose drive the URI lowercased under the host's uppercase root", () => {
    const root = "C:\\Users\\runner\\workspace";
    expect(ruleForPath(rules, root, "c:/Users/runner/workspace/src/math.test.ts")).toBe(rules[0]);
    expect(ruleForPath(rules, root, "c:/Users/runner/workspace/src/math.ts")).toBeUndefined();
  });

  it("folds a trailing separator and UNC case, and rejects a sibling sharing the root's prefix", () => {
    expect(ruleForPath(rules, "C:\\repo\\", "c:/repo/x.test.ts")).toBe(rules[0]);
    expect(ruleForPath(rules, "\\\\Server\\Share\\repo", "//server/share/repo/a.test.ts")).toBe(
      rules[0],
    );
    expect(ruleForPath(rules, "C:\\repo", "c:/repo2/x.test.ts")).toBeUndefined();
  });

  it("keeps POSIX paths case-sensitive", () => {
    expect(ruleForPath(rules, "/home/u/Proj", "/home/u/proj/a.test.ts")).toBeUndefined();
  });
});
