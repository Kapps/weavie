import { clickIntoEditor, openFile, pressDocumentEnd, typeInEditor } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { ZOOM_IMAGE_SRC } from "../harness/git-workspace";

// Open a markdown file → edit it → toggle preview → the preview renders HTML reflecting the edited content
// (emphasis becomes markup, a new heading appears). The preview reads the editor's reactive content (no
// host round-trip), so headless-only.
test("markdown preview renders edited content as HTML", async ({ page }) => {
  await openFile(page, "README.md");

  const heading = `Marker ${Date.now()}`;
  await clickIntoEditor(page);
  await pressDocumentEnd(page);
  await typeInEditor(page, `\n\n# ${heading}\n`);

  await page.locator(".editor-preview-toggle").click();

  const preview = page.locator(".editor-preview-body");
  await expect(preview).toBeVisible();
  // The seed file's "**world**" became real emphasis markup, not literal asterisks...
  await expect(preview.locator("strong")).toHaveText("world");
  // ...and the heading typed into the editor rendered as an <h1>.
  await expect(preview.locator("h1", { hasText: heading })).toBeVisible();
  // The seed's ```ts fence was syntax-highlighted (hljs token spans survived the sanitize)...
  await expect(preview.locator("pre.hljs .hljs-keyword").first()).toBeVisible();
  // ...and the ```mermaid fence was rendered to an SVG by the async hydrate pass. mermaid is a lazily
  // code-split chunk (fetched only on hydrate), so allow past the 5s default for a loaded CI runner to pull
  // it — Playwright keeps polling, so this still fails if the SVG never appears. `> svg` is the diagram
  // itself; the wrapper also carries the embed-zoom magnifier button (its own svg).
  await expect(preview.locator(".mermaid-rendered > svg")).toBeVisible({ timeout: 15_000 });
});

// An <img> wider than the page narrows to fit and keeps its attributes' ratio; a lone height attribute holds.
test("sized images keep their aspect ratio and a height-only image keeps its height", async ({
  page,
}) => {
  await openFile(page, "README.md");
  await clickIntoEditor(page);
  await pressDocumentEnd(page);
  await page.keyboard.insertText(
    `\n\n<img alt="wide" width="5000" height="2000" src="${ZOOM_IMAGE_SRC}" />\n\n<img alt="short" height="40" src="${ZOOM_IMAGE_SRC}" />\n`,
  );
  await page.locator(".editor-preview-toggle").click();

  const preview = page.locator(".editor-preview-body");
  const wide = preview.getByAltText("wide");
  await expect(wide).toHaveJSProperty("naturalWidth", 200);
  const box = (await wide.boundingBox())!;
  expect(box.width).toBeLessThanOrEqual((await preview.boundingBox())!.width);
  expect(box.width / box.height).toBeCloseTo(2.5, 1);

  const short = preview.getByAltText("short");
  await expect(short).toHaveJSProperty("naturalWidth", 200);
  expect(await short.boundingBox()).toMatchObject({ width: 100, height: 40 });
});
