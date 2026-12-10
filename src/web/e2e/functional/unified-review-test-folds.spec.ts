import type { Locator, Page } from "@playwright/test";
import { runCommand } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { awaitReviewSet } from "../harness/navigator";
import { appliedEdit } from "../harness/review";

const testName = "math.test.ts";
// Each body line names its own line number, so an assertion reads which line it found.
const block = (name: string, start: number): string[] => [
  `  it("${name}", () => {`,
  ...Array.from({ length: 10 }, (_, index) => `    expect(${name}${start + index}).toBe(true);`),
  "  });",
  "",
];
const baseline = [
  'import { describe, expect, it } from "vitest";',
  "",
  'describe("math", () => {',
  ...block("adds", 5),
  ...block("subtracts", 18),
  ...block("multiplies", 31),
  "});",
];
// One line changed inside "adds" (line 8) and one inside "multiplies" (line 34); "subtracts" is untouched.
const changed = baseline.map((line, index) =>
  index === 7 || index === 33 ? line.replace("toBe(true)", "toBe(false)") : line,
);
const rule = {
  glob: "**/*.test.ts",
  symbol: "^(?:describe|it|test)\\((?:'|\")(.+?)(?:'|\")",
  runOne: "true",
  nameSeparator: " > ",
};

test.use({
  fakeScript: {
    steps: [
      { op: "mcp", tool: "setSetting", args: { key: "test.profile", value: [rule] } },
      { op: "edit", path: `{{WORKSPACE}}/${testName}`, content: baseline.join("\n") },
      ...appliedEdit(testName, changed.join("\n")),
    ],
  },
});

// The e2e host runs no TypeScript server, so the page answers document symbols the way tsgo shapes vitest blocks.
async function provideSymbols(page: Page): Promise<void> {
  await page.evaluate((name) => {
    const monaco = (window as unknown as { __WEAVIE_MONACO__: typeof import("monaco-editor") })
      .__WEAVIE_MONACO__;
    const symbol = (label: string, start: number, end: number, children: unknown[]) => ({
      name: `${label} callback`,
      detail: "",
      kind: monaco.languages.SymbolKind.Function,
      tags: [],
      range: { startLineNumber: start, startColumn: 3, endLineNumber: end, endColumn: 5 },
      selectionRange: {
        startLineNumber: start,
        startColumn: 3,
        endLineNumber: start,
        endColumn: 5,
      },
      children,
    });
    monaco.languages.registerDocumentSymbolProvider("*", {
      provideDocumentSymbols: (model) =>
        model.uri.path.endsWith(`/${name}`)
          ? ([
              symbol('describe("math")', 3, 43, [
                symbol('it("adds")', 4, 15, []),
                symbol('it("subtracts")', 17, 28, []),
                symbol('it("multiplies")', 30, 41, []),
              ]),
            ] as never)
          : [],
    });
  }, testName);
}

async function openReview(page: Page): Promise<Locator> {
  await awaitReviewSet(page, [testName]);
  await provideSymbols(page);
  await page.locator(".editor-empty-review").click();
  return page.locator(".unified-review-file", {
    has: page.locator(".unified-review-file-name", { hasText: testName }),
  });
}

const line = (section: Locator, text: string): Locator =>
  section.locator(".view-line", { hasText: text });

test("a changed test shows as its name and counts, and opens by click, by Alt+\\ and by Next Change", async ({
  page,
}) => {
  const section = await openReview(page);
  const folds = section.locator(".review-test-fold");
  await expect(folds).toHaveText([/⋯\s\+1\s−1/, /⋯\s\+1\s−1/]);
  await expect(line(section, 'it("adds"')).toBeVisible();
  await expect(line(section, 'it("multiplies"')).toBeVisible();
  await expect(line(section, "adds8).toBe(false)")).toHaveCount(0);
  await expect(line(section, 'it("subtracts"')).toHaveCount(0);

  await folds.first().click();
  await expect(line(section, "adds8).toBe(false)")).toBeVisible();
  await expect(folds).toHaveCount(1);

  await line(section, 'it("adds"').click();
  await page.keyboard.press("Alt+Backslash");
  await expect(folds).toHaveCount(0);
  await expect(line(section, "multiplies34).toBe(false)")).toBeVisible();
  await expect(section.locator(".unified-review-file-tests")).toHaveAttribute(
    "aria-pressed",
    "true",
  );

  await page.keyboard.press("Alt+Backslash");
  await expect(folds).toHaveCount(2);

  await runCommand(page, "Next Change");
  await expect(line(section, "adds8).toBe(false)")).toBeVisible();
  await expect(folds).toHaveCount(1);
});
