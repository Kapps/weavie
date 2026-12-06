import { mkdir, rm, writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Page } from "@playwright/test";
import { openFile } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { PIXEL_RED } from "../harness/git-workspace";
import { LANDSCAPE_PNG, landscapeMedia } from "../harness/media-fixtures";
import { appliedEdit } from "../harness/review";

test.use({ markdownView: "preview" });

const preview = (page: Page) => page.locator(".editor-preview-body");
const input = (page: Page) => page.locator(".wv-preview-block-input");

const GUIDE = [
  "# Guide",
  "",
  "![beside](images/app.png)",
  "",
  '<img alt="html" src="./images/app.png">',
  "",
  "![parent](../docs/images/app.png)",
  "",
  "![root](/docs/images/app.png)",
  "",
  "![spaced](<images/my shot.png>)",
  "",
  "![dotted](/docs/../docs//images/app.png)",
  "",
  '<picture><source srcset="images/app.png 1x, images/a,b.png 2x"><img alt="picture"></picture>',
  "",
  '<video src="../landscape.webm" poster="images/app.png" preload="metadata"></video>',
  "",
].join("\n");

test.describe("workspace images", () => {
  test.use({
    workspaceSeed: {
      run: async (workspace: string) => {
        await landscapeMedia.run(workspace);
        await mkdir(join(workspace, "docs", "images"), { recursive: true });
        await writeFile(join(workspace, "docs", "images", "app.png"), PIXEL_RED);
        await writeFile(join(workspace, "docs", "images", "my shot.png"), PIXEL_RED);
        await writeFile(join(workspace, "docs", "images", "a,b.png"), LANDSCAPE_PNG);
        await writeFile(join(workspace, "docs", "guide.md"), GUIDE);
      },
    },
  });

  // Every way a document addresses a workspace image loads it from the session's media route, never from the
  // page's own URL, and a change on disk redraws it.
  test("load from the previewed file's folder and follow the file on disk", async ({
    page,
    weavie,
  }) => {
    const stray: string[] = [];
    page.on("request", (request) => {
      const { pathname } = new URL(request.url());
      if (pathname.endsWith(".png") && !pathname.startsWith("/weavie-media/")) stray.push(pathname);
    });
    await openFile(page, "guide.md");
    const image = (alt: string) => preview(page).getByAltText(alt, { exact: true });
    for (const alt of ["beside", "html", "parent", "root", "spaced", "dotted", "picture"]) {
      await expect(image(alt)).toHaveJSProperty("naturalWidth", 8);
    }
    await expect(preview(page).locator("source")).toHaveAttribute(
      "srcset",
      /\/app\.png\?\S+ 1x, \S+\/a%2Cb\.png\?\S+ 2x$/,
    );

    await writeFile(join(weavie.workspace, "docs", "images", "app.png"), LANDSCAPE_PNG);
    for (const alt of ["beside", "html", "parent", "root", "dotted", "picture"]) {
      await expect(image(alt)).toHaveJSProperty("naturalWidth", 1600);
    }
    await expect(image("spaced")).toHaveJSProperty("naturalWidth", 8);
    await rm(join(weavie.workspace, "docs", "images", "my shot.png"));
    await expect(image("spaced")).toHaveJSProperty("naturalWidth", 0);
    await expect(preview(page).locator("video")).toHaveJSProperty("videoWidth", 640);
    expect(stray).toEqual([]);
  });
});

const MATHS = [
  "# Maths",
  "",
  "A $\\color{red}{\\bigstar}$ costs $5 and $10.",
  "",
  "Say $a + x$ x and $\\notacommand$ y.",
  "",
  "$$",
  "\\sqrt{x^2 + 1}",
  "$$",
  "",
].join("\n");
const seedMaths = {
  run: (workspace: string) => writeFile(join(workspace, "maths.md"), MATHS),
};

const star = (page: Page) => preview(page).locator(".math-rendered .katex-html", { hasText: "★" });

test.describe("maths", () => {
  test.use({ workspaceSeed: seedMaths });

  test("renders dollar-delimited TeX, leaves prices alone, and edits as text", async ({ page }) => {
    await openFile(page, "maths.md");
    // KaTeX is a lazily loaded chunk, so allow a loaded CI runner time to pull it.
    await expect(star(page)).toBeVisible({ timeout: 15_000 });
    await expect.poll(() => page.evaluate(() => document.fonts.check("1em KaTeX_Main"))).toBe(true);
    const glyph = star(page).locator("span", { hasText: "★" }).last();
    expect(await glyph.evaluate((element) => getComputedStyle(element).color)).toBe(
      "rgb(255, 0, 0)",
    );
    await expect(preview(page).locator("p:has(.math-rendered)").first()).toContainText(
      "costs $5 and $10.",
    );
    await expect(preview(page).locator(".math-display .katex-display svg")).toBeVisible();

    // A click after text a formula also holds, or after a formula KaTeX refuses, lands there in the source.
    const source = "Say $a + x$ x and $\\notacommand$ y.";
    for (const [text, caret] of [
      [" x and ", "Say $a + x$ x".length],
      [" y.", source.length - 1],
    ] as const) {
      const point = await preview(page)
        .locator("p", { hasText: "Say" })
        .evaluate((paragraph, start) => {
          const node = [...paragraph.childNodes].find((child) => child.textContent === start);
          const range = document.createRange();
          range.setStart(node as Node, 1);
          range.setEnd(node as Node, 2);
          const box = range.getBoundingClientRect();
          return { x: box.right - 1, y: box.top + box.height / 2 };
        }, text);
      await page.mouse.click(point.x, point.y);
      await expect(input(page)).toHaveValue(source);
      await expect(input(page)).toHaveJSProperty("selectionStart", caret);
      await page.keyboard.press("Escape");
    }

    await star(page).click();
    await input(page).fill("Now $`\\color{red}{\\bigstar}`$ costs $7.");
    await page.keyboard.press("Escape");
    await expect(star(page)).toBeVisible();
    await expect(preview(page)).toContainText("costs $7.");
  });
});

test.describe("an agent removing a document's only formula", () => {
  test.use({
    workspaceSeed: {
      run: (workspace) => writeFile(join(workspace, "only.md"), "Intro\n$$\nx^2\n$$\n\nAfter.\n"),
    },
    fakeScript: { steps: appliedEdit("only.md", "Intro\n\nAfter.\n") },
  });

  // The formula sits right under a paragraph, so only the maths parser reads it as a block of its own.
  test("marks the formula as removed from the first paint and renders it when shown", async ({
    page,
  }) => {
    await expect(page.locator(".editor-empty-review")).toBeVisible({ timeout: 20_000 });
    await openFile(page, "only.md");
    await expect(preview(page).locator(".wv-md-removed")).toBeVisible();
    await expect(preview(page).locator(".wv-md-changed")).toHaveCount(0);
    await preview(page).locator(".wv-md-removed .wv-md-bar").click();
    await expect(preview(page).locator(".wv-md-removed-body .katex-display")).toBeVisible({
      timeout: 15_000,
    });
  });
});

test.describe("an agent's change to a paragraph holding maths", () => {
  test.use({
    workspaceSeed: seedMaths,
    fakeScript: {
      steps: appliedEdit(
        "maths.md",
        MATHS.replace(
          "$\\color{red}{\\bigstar}$ costs",
          // A function, since "$`" in a replacement string means the text before the match.
          () => "$`\\color{red}{\\bigstar}`$ is priced at",
        ).replace("$$\n\\sqrt{x^2 + 1}\n$$\n", ""),
      ),
    },
  });

  test("marks the changed words around the formula and leaves the formula whole", async ({
    page,
  }) => {
    await expect(page.locator(".editor-empty-review")).toBeVisible({ timeout: 20_000 });
    await openFile(page, "maths.md");
    await expect(star(page)).toBeVisible({ timeout: 15_000 });
    await preview(page).locator(".wv-md-bar").first().click();
    await expect(preview(page).locator(".wv-md-ins")).toContainText(["priced"]);
    await expect(preview(page).locator(".wv-md-del")).toContainText(["costs"]);
    await expect(preview(page).locator(".math-rendered :is(.wv-md-ins, .wv-md-del)")).toHaveCount(
      0,
    );
    await expect(star(page)).toBeVisible();

    await preview(page).locator(".wv-md-removed .wv-md-bar").click();
    await expect(preview(page).locator(".wv-md-removed-body .katex-display svg")).toBeVisible();
  });
});
