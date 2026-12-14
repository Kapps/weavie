import { readFile } from "node:fs/promises";
import { join } from "node:path";
import type { Locator, Page } from "@playwright/test";
import { promptCommand, runCommand } from "../harness/actions";
import type { FakeStep } from "../harness/fake-claude";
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

const steps: FakeStep[] = [
  { op: "mcp", tool: "setSetting", args: { key: "test.profile", value: [rule] } },
  { op: "edit", path: `{{WORKSPACE}}/${testName}`, content: baseline.join("\n") },
  ...appliedEdit(testName, changed.join("\n")),
];

// The review draws only the lines in its viewport, so every line the steps assert on fits in one: open tests, the
// run lenses that arrive after the symbols, and the line typed above "adds" would otherwise push lines out of view.
test.use({ fakeScript: { steps }, viewport: { width: 1280, height: 1600 } });

// The e2e host runs no TypeScript server, so the page answers document symbols the way tsgo shapes vitest blocks.
async function provideSymbols(page: Page): Promise<void> {
  // The editor host publishes monaco once its services start, which can trail the review set reaching the page.
  await page.waitForFunction(() => window.__WEAVIE_MONACO__ !== undefined);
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
    // Each block runs from its opening line to the next line closing at the same indent, read from the live text.
    const block = (lines: string[], label: string, children: unknown[]) => {
      // The label without its closing parenthesis, which the source line follows with the callback.
      const start = lines.findIndex((text) => text.includes(label.slice(0, -1)));
      const indent = lines[start]!.length - lines[start]!.trimStart().length;
      const end = lines.findIndex(
        (text, index) => index > start && text === `${" ".repeat(indent)}});`,
      );
      return symbol(label, start + 1, end + 1, children);
    };
    monaco.languages.registerDocumentSymbolProvider("*", {
      provideDocumentSymbols: (model) => {
        if (!model.uri.path.endsWith(`/${name}`)) return [];
        const lines = model.getLinesContent();
        return [
          block(lines, 'describe("math")', [
            block(lines, 'it("adds")', []),
            block(lines, 'it("subtracts")', []),
            block(lines, 'it("multiplies")', []),
          ]),
        ] as never;
      },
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

// Flake 2026-12-13 01:11 UTC (Windows): https://github.com/kapps/weavie/actions/runs/49048431273/job/150873580926 — no
// fold drew: the rule lookup missed a `c:/` model path under its `C:\` root, and a rule set after mount never applied.
// Flake 2026-12-13 (macOS): https://github.com/kapps/weavie/actions/runs/49048431273/job/150874431639 — the opened
// "multiplies" body sat below the review's viewport (run lenses arriving late push lines down) and the review draws
// only lines in view; the spec now uses a viewport the whole file fits in.
// Flake 2026-12-14 (Linux): https://github.com/kapps/weavie/actions/runs/49245025189/job/151503570073 — Next Change
// did nothing: the typed line's autosave re-pushed the file's unchanged review while the palette was open, and the
// palette's captured command refused a new options object; it now compares what the options render.
test("a changed test shows as its name and counts, and opens by click, by Alt+\\ and by Next Change", async ({
  page,
  weavie,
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

  // A line typed above an opened test moves it, and it stays open.
  const unsaved = await readFile(join(weavie.workspace, testName), "utf8");
  const revBeforeTyping = await page.evaluate(() => window.__WEAVIE_REVIEW__?.rev);
  await line(section, 'it("adds"').click();
  await page.keyboard.press("Home");
  await page.keyboard.press("Enter");
  // Lines 1-3 show as the typed line's context only once the review has diffed it; the checks below read that file.
  await expect(line(section, 'describe("math"')).toBeVisible();
  await expect(section.locator(".line-numbers.active-line-number")).toHaveText("5");
  await expect(line(section, "adds8).toBe(false)")).toBeVisible();
  await expect(folds).toHaveCount(1);
  // That line's save settles here, so the palette step below meets only its own save.
  await expect.poll(() => readFile(join(weavie.workspace, testName), "utf8")).not.toBe(unsaved);
  await expect
    .poll(() => page.evaluate(() => window.__WEAVIE_REVIEW__?.rev))
    .not.toBe(revBeforeTyping);

  await folds.first().click();
  await expect(folds).toHaveCount(0);
  await expect(line(section, "multiplies34).toBe(false)")).toBeVisible();
  const toggle = section.locator(".unified-review-file-tests");
  await expect(toggle).toHaveAttribute("aria-pressed", "true");

  // With every test on show open, Alt+\ closes them all, and opens them all again.
  await line(section, 'it("adds"').click();
  await page.keyboard.press("Alt+Backslash");
  await expect(folds).toHaveCount(2);
  await page.keyboard.press("Alt+Backslash");
  await expect(folds).toHaveCount(0);
  await page.keyboard.press("Alt+Backslash");
  await expect(folds).toHaveCount(2);

  await runCommand(page, "Next Change");
  await expect(line(section, "adds8).toBe(false)")).toBeVisible();
  await expect(folds).toHaveCount(1);

  // A save that re-pushes the same review while the palette is open leaves the picked command acting.
  const rev = await page.evaluate(() => window.__WEAVIE_REVIEW__?.rev);
  await page.keyboard.press("End");
  await page.keyboard.type(" ");
  const pick = await promptCommand(page, "Next Change");
  await expect
    .poll(() => readFile(join(weavie.workspace, testName), "utf8"))
    .toContain("adds8).toBe(false); \n");
  await expect.poll(() => page.evaluate(() => window.__WEAVIE_REVIEW__?.rev)).not.toBe(rev);
  await pick();
  await expect(line(section, "multiplies34).toBe(false)")).toBeVisible();
  await expect(folds).toHaveCount(0);
});

test.describe("a hint inside a test", () => {
  test.use({
    fakeScript: {
      steps: [
        ...steps,
        {
          op: "mcp",
          tool: "addReviewHint",
          args: { path: testName, line: 34, severity: "bug", text: "Inside multiplies" },
        },
      ],
    },
  });

  // Flake 2026-12-13 01:11 UTC (Windows): https://github.com/kapps/weavie/actions/runs/49048431273/job/150873580926 —
  // provideSymbols read window.__WEAVIE_MONACO__ before the editor host published it; it now waits for it. A remount
  // that drew before its tests were found also wiped the kept pointed tests and reopened "multiplies"; it now keeps them.
  test("opens the test it points into", async ({ page }) => {
    const section = await openReview(page);
    const folds = section.locator(".review-test-fold");
    await expect(line(section, "multiplies34).toBe(false)")).toBeVisible();
    await expect(folds).toHaveCount(1);
    await expect(line(section, "adds8).toBe(false)")).toHaveCount(0);

    // Closed by the reader, it stays closed when the file mounts again.
    await section.locator(".codicon-folding-expanded").click();
    await expect(folds).toHaveCount(2);
    await line(section, 'it("adds"').click();
    await page.keyboard.press("Alt+BracketLeft");
    await expect(section.locator(".view-line")).toHaveCount(0);
    await page.keyboard.press("Alt+BracketLeft");
    await expect(folds).toHaveCount(2);
    await expect(line(section, "multiplies34).toBe(false)")).toHaveCount(0);
  });
});
