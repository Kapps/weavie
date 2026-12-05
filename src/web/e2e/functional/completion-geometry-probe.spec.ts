import { readFile } from "node:fs/promises";
import { join } from "node:path";
import type { IPosition, editor as MonacoEditor } from "monaco-editor";
import { awaitEditorReady } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { appliedEdit, reviewFileSegment } from "../harness/review";
import { awaitReviewScrollSettled, scrollReview } from "../harness/review-scroll";

const paths = ["a-widgets.ts", "b-widgets.ts"];
const content = Array.from(
  { length: 300 },
  (_, index) => `export const value${index} = ${index};`,
).join("\n");

test.use({ fakeScript: { steps: paths.flatMap((path) => appliedEdit(path, content)) } });

test("scrolled review completions stay at the caret and belong to their editor", async ({
  page,
}) => {
  await expect(page.locator(".editor-empty-review")).toContainText("2");
  await awaitEditorReady(page);
  await page.evaluate(() => {
    window.__WEAVIE_MONACO__!.languages.registerCompletionItemProvider("typescript", {
      triggerCharacters: ["."],
      provideCompletionItems: (_model, position) => ({
        suggestions: [
          {
            label: "reviewCompletion",
            kind: 1,
            insertText: "reviewCompletion",
            range: {
              startLineNumber: position.lineNumber,
              endLineNumber: position.lineNumber,
              startColumn: position.column,
              endColumn: position.column,
            },
          },
        ],
      }),
    });
  });
  await page.locator(".editor-empty-review").click();
  for (const path of paths) {
    await scrollReview(page, "start");
    await reviewFileSegment(page, path).click();
    const section = page.locator(".unified-review-file", {
      has: page.locator(".unified-review-file-name", { hasText: path }),
    });
    await expect(section.locator(".view-line").first()).toBeVisible();
    const scrollbar = page.getByRole("scrollbar", { name: "Review scroll position" });
    const initial = await scrollbar.getAttribute("aria-valuenow");
    await page.evaluate(() => {
      const samples: object[] = [];
      const record = () => {
        const current = document.querySelector(".suggest-widget.visible");
        const section = document.activeElement?.closest(".unified-review-file");
        const cursors = section ? [...section.querySelectorAll<HTMLElement>(".cursor")].map(c => [c.offsetWidth,c.offsetHeight,c.style.display,c.style.visibility]) : [];
        samples.push([Math.round(performance.now()),document.querySelector('[aria-label="Review scroll position"]')?.getAttribute("aria-valuenow"),current?.getBoundingClientRect().height,cursors]);
        if (samples.length < 240) requestAnimationFrame(record);
      };
      (window as any).__currentReviewGeometry = samples;
      requestAnimationFrame(record);
    });
    await scrollbar.press("PageDown");
    if (process.env.DIAGNOSTIC_SETTLED === "1") {
      await expect(scrollbar).not.toHaveAttribute("aria-valuenow", initial ?? "");
      await awaitReviewScrollSettled(page);
    }
    await section
      .locator(".view-line")
      .nth(3)
      .click({ position: { x: 10, y: 8 } });
    await page.keyboard.press("Home");
    await page.keyboard.type(".");
    const widget = page.locator(".suggest-widget.visible");
    await expect(widget).toContainText("reviewCompletion");
    await expect(widget).toBeInViewport();
    const bounds = await widget.boundingBox();
    const caret = await section.locator(".cursor").first().boundingBox();
    console.log("REVIEW GEOMETRY",path,JSON.stringify({bounds,caret,samples:await page.evaluate(()=>(window as any).__currentReviewGeometry)}));
    if (bounds === null || caret === null) throw new Error("Completion or caret is missing");
    expect(Math.abs(bounds.x - caret.x)).toBeLessThan(10);
    expect(
      Math.min(
        Math.abs(bounds.y - caret.y - caret.height),
        Math.abs(bounds.y + bounds.height - caret.y),
      ),
    ).toBeLessThan(10);
    expect(
      await widget.evaluate((element) => element.closest(".unified-review-virtual-list")),
    ).toBeNull();
    await widget.getByText("reviewCompletion", { exact: true }).click();
    await expect(section.locator(".view-line", { hasText: "reviewCompletion" })).toBeVisible();
    const focused = await page.evaluate(() =>
      (window.__WEAVIE_MONACO__!.editor.getEditors() as MonacoEditor.IStandaloneCodeEditor[])
        .filter((editor) => editor.hasWidgetFocus())
        .map((editor) => editor.getModel()?.uri.path),
    );
    expect(focused).toHaveLength(1);
    expect(focused[0]).toMatch(new RegExp(`${path.replace(".", "\\.")}$`));
    await section.locator(".unified-review-file-toggle").click();
    await expect(section.locator(".monaco-editor")).toHaveCount(0);
    await expect(page.locator(".suggest-widget")).toHaveCount(0);
    await expect
      .poll(async () =>
        page.evaluate(
          () =>
            document.querySelectorAll(".embedded-editor-overflow-widgets").length -
            document.querySelectorAll(".unified-review-editor-viewport > .monaco-editor").length,
        ),
      )
      .toBe(0);
  }
});

