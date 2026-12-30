import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Page } from "@playwright/test";
import { awaitEditorReady, openFile } from "../harness/actions";
import type { FakeStep } from "../harness/fake-claude";
import { expect, test } from "../harness/fixtures";
import { appliedEdit } from "../harness/review";

const source = "Total.cs";

// Each setting change waits for the test to create its signal file.
const setHints = (value: string): FakeStep[] => [
  { op: "waitFile", path: `{{WORKSPACE}}/.set-${value}` },
  { op: "mcp", tool: "setSetting", args: { key: "editor.inlayHints", value } },
];

test.use({
  fakeScript: {
    steps: [
      ...appliedEdit(source, "var total = Add(1, 2);\n"),
      ...setHints("on"),
      ...setHints("offInReviews"),
    ],
  },
});

/** The review file's hint mode as Monaco resolved it. */
const reviewHintMode = (page: Page): Promise<string | undefined> =>
  page.evaluate(() => {
    const { editor } = (window as unknown as { __WEAVIE_MONACO__: typeof import("monaco-editor") })
      .__WEAVIE_MONACO__;
    return editor
      .getEditors()
      .find((candidate) => candidate.getDomNode()?.closest(".unified-review-file"))
      ?.getOption(editor.EditorOption.inlayHints).enabled;
  });

test("inlay hints show in the editor and stay out of the review until the user turns them on", async ({
  page,
  weavie,
}) => {
  await awaitEditorReady(page);
  await page.evaluate(() => {
    const { languages } = (
      window as unknown as { __WEAVIE_MONACO__: typeof import("monaco-editor") }
    ).__WEAVIE_MONACO__;
    languages.registerInlayHintsProvider("csharp", {
      provideInlayHints: () => ({
        hints: [{ label: ": int", position: { lineNumber: 1, column: 10 } }],
        dispose: () => {},
      }),
    });
  });
  const hinted = { hasText: "total: int" };
  await openFile(page, source);
  await expect(page.locator(".editor-surface .view-line", hinted)).toBeVisible();

  await page.locator(".editor-review-open").click();
  const review = page.locator(".unified-review-file");
  await expect(review.locator(".view-line", { hasText: "var total = Add" })).toBeVisible();
  expect(await reviewHintMode(page)).toBe("off");

  await writeFile(join(weavie.workspace, ".set-on"), "");
  await expect(review.locator(".view-line", hinted)).toBeVisible();

  await writeFile(join(weavie.workspace, ".set-offInReviews"), "");
  await expect(review.locator(".view-line", { hasText: "var total = Add" })).toBeVisible();
  await expect(review.locator(".view-line", hinted)).toHaveCount(0);
});
