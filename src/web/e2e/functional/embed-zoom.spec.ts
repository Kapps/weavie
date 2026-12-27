import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import {
  activeSessionSlot,
  createSession,
  openFile,
  promptCommand,
  runCommand,
  waitForSessionSwitch,
} from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { ZOOM_IMAGE_SRC } from "../harness/git-workspace";

test("preview embeds zoom into the full-app lightbox (magnifier, arrows, Escape, palette)", async ({
  page,
  weavie,
}) => {
  // zoom.md is seeded with an image (first) and a mermaid fence (second) — see git-workspace.ts.
  await openFile(page, "zoom.md");
  await page.locator(".editor-preview-toggle").click();

  const preview = page.locator(".editor-preview-body");
  await expect(preview.locator("img")).toBeVisible();
  // Mermaid hydrates async from a code-split chunk; the magnifier is re-installed after it lands.
  await expect(preview.locator(".mermaid-rendered > svg")).toBeVisible({ timeout: 15_000 });
  await expect(preview.locator(".embed-zoom")).toHaveCount(2);

  const imgButton = preview.locator("span.embed-zoom .embed-zoom-btn");
  await preview.locator("span.embed-zoom img").hover();
  await expect(imgButton).toHaveCSS("opacity", "0.85");
  await expect(imgButton).toHaveAttribute("title", "Zoom");

  // Click it: the lightbox portals to <body> and covers the ENTIRE viewport — over the terminal pane too.
  await imgButton.click();
  const lightbox = page.locator(".embed-lightbox");
  await expect(lightbox).toBeVisible();
  const box = await lightbox.boundingBox();
  expect(box).toEqual({ x: 0, y: 0, ...page.viewportSize() });
  await expect(lightbox.locator(".embed-lightbox-body img")).toBeVisible();
  // The image sits above the mermaid fence in zoom.md, so it's embed 1 of 2 in document order.
  const count = lightbox.locator(".embed-lightbox-count");
  await expect(count).toHaveText("1 / 2 (←/→)");

  // Arrows step (and wrap) between the embeds; the body swaps to the diagram clone.
  await page.keyboard.press("ArrowRight");
  await expect(count).toHaveText("2 / 2 (←/→)");
  await expect(lightbox.locator(".embed-lightbox-body .mermaid-rendered > svg")).toBeVisible();
  await page.keyboard.press("ArrowRight");
  await expect(count).toHaveText("1 / 2 (←/→)");
  await page.keyboard.press("ArrowLeft");
  await expect(count).toHaveText("2 / 2 (←/→)");

  await page.keyboard.press("Escape");
  await expect(lightbox).toHaveCount(0);

  await preview.getByRole("heading", { name: "Zoomables" }).click();
  await expect(preview.locator(".wv-preview-block-input")).toBeFocused();
  await writeFile(
    join(weavie.home, ".weavie", "keybindings.json"),
    JSON.stringify([{ key: "alt+z", command: "weavie.editor.zoomEmbed" }]),
  );
  const zoomEmbed = await promptCommand(page, "Zoom Embed");
  await expect(page.locator(".tb-omnibar-row", { hasText: "Zoom Embed" })).toContainText("Alt+Z");
  await zoomEmbed();
  await expect(count).toHaveText("1 / 2 (←/→)");
  // The command's own shortcut keeps stepping while the lightbox has the keys.
  await page.keyboard.press("Alt+z");
  await expect(count).toHaveText("2 / 2 (←/→)");

  // Wheel zooms toward the cursor: the diagram grows, the hint shows the factor. The cursor sits at the
  // horizontal center, so the diagram stays centered until the drag below moves it.
  const diagram = lightbox.locator(".mermaid-rendered > svg");
  const fitted = (await diagram.boundingBox())!;
  const { width, height } = page.viewportSize()!;
  await page.mouse.move(width / 2, height / 2 - 6); // body sits centered above the hint row
  await page.mouse.wheel(0, -600);
  await expect(count).toContainText("× — drag to pan, 0 resets");
  const zoomed = (await diagram.boundingBox())!;
  expect(zoomed.width / fitted.width).toBeCloseTo(Math.exp(0.9), 2);
  expect(zoomed.height / fitted.height).toBeCloseTo(Math.exp(0.9), 2);
  expect(zoomed.x + zoomed.width / 2).toBeCloseTo(fitted.x + fitted.width / 2, 0);

  // Dragging a zoomed embed pans it.
  await page.mouse.down();
  await page.mouse.move(width / 2 + 80, height / 2 + 40);
  await page.mouse.up();
  expect((await diagram.boundingBox())!.x - zoomed.x).toBeCloseTo(80, 0);

  // `0` resets to the fitted view and the hint drops the zoom part.
  await page.keyboard.press("0");
  await expect.poll(() => diagram.boundingBox()).toEqual(fitted);
  await expect(count).toHaveText("2 / 2 (←/→)");

  // Backdrop click closes; a click on the embed itself must NOT dismiss.
  await lightbox.locator(".embed-lightbox-body").click();
  await expect(lightbox).toBeVisible();
  await lightbox.click({ position: { x: 10, y: 10 } });
  await expect(lightbox).toHaveCount(0);
});

// The author's width is dropped, and an SVG with no size of its own takes the viewer's.
test("an image in a <picture> and an SVG with only a viewBox both zoom by the whole factor", async ({
  page,
  weavie,
}) => {
  const vector = Buffer.from(
    '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 50"><rect width="100" height="50"/></svg>',
  ).toString("base64");
  await writeFile(
    join(weavie.workspace, "picture.md"),
    `<picture><img alt="pictured" width="10%" src="${ZOOM_IMAGE_SRC}"></picture>\n\n<img alt="vector" src="data:image/svg+xml;base64,${vector}">\n`,
  );
  await openFile(page, "picture.md");
  await page.locator(".editor-preview-toggle").click();
  const preview = page.locator(".editor-preview-body");
  await preview.getByAltText("pictured").hover();
  await preview.locator(".embed-zoom-btn").first().click();
  const image = page.locator(".embed-lightbox img");
  await expect.poll(() => image.boundingBox()).toMatchObject({ width: 200, height: 80 });
  await page.keyboard.press("+");
  await expect.poll(() => image.boundingBox()).toMatchObject({ width: 250, height: 100 });

  await page.keyboard.press("ArrowRight");
  await expect(page.locator(".embed-lightbox-count")).toHaveText("2 / 2 (←/→)");
  const width = async () => (await image.boundingBox())!.width;
  await expect.poll(width).toBeGreaterThan(300);
  const fitted = await width();
  for (let press = 0; press < 10; press++) await page.keyboard.press("+");
  await expect(page.locator(".embed-lightbox-count")).toContainText("8.0×");
  await expect.poll(async () => (await width()) / fitted).toBeCloseTo(8, 2);
});

test("a fullscreen preview outlives zooming an image whose author wrote Weavie's own pane mark", async ({
  page,
  weavie,
}) => {
  await writeFile(
    join(weavie.workspace, "marked.md"),
    `<img data-kind="photo" alt="marked" src="${ZOOM_IMAGE_SRC}">\n`,
  );
  await openFile(page, "marked.md");
  await page.locator(".editor-preview-toggle").click();
  const preview = page.locator(".editor-preview-body");
  await expect(preview.getByAltText("marked")).toBeVisible();
  await page.locator(".editor-surface .pane-fullscreen").click();
  await expect(page.locator(".pane-area.fullscreen")).toBeVisible();

  await preview.getByAltText("marked").hover();
  await preview.locator(".embed-zoom-btn").click();
  const lightbox = page.locator(".embed-lightbox");
  await expect(lightbox).toBeFocused();
  await expect(preview).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(lightbox).toHaveCount(0);
  await expect(preview).toBeVisible();
});

test("a lightbox blocks session shortcuts from changing the workspace behind it", async ({
  page,
}) => {
  const ownerSlot = await activeSessionSlot(page);
  await createSession(page, { branch: "e2e/embed-modal", provider: "claude" });
  await expect(page.locator(".session-chip")).toHaveCount(2);
  const otherSlot = await activeSessionSlot(page);
  await page.locator(`.session-chip[data-session-slot="${ownerSlot}"]`).click();
  await expect(page.locator(".session-chip.active")).toHaveAttribute(
    "data-session-slot",
    ownerSlot,
  );

  await openFile(page, "zoom.md");
  await page.locator(".editor-preview-toggle").click();
  const preview = page.locator(".editor-preview-body");
  await expect(preview.locator("img")).toBeVisible();
  await preview.locator("span.embed-zoom img").hover();
  await preview.locator("span.embed-zoom .embed-zoom-btn").click();

  const lightbox = page.locator(".embed-lightbox");
  await expect(lightbox).toBeVisible();
  await expect(lightbox).toBeFocused();
  await page.keyboard.press("Tab");
  await expect(lightbox).toBeFocused();
  await page.keyboard.press("Shift+Tab");
  await expect(lightbox).toBeFocused();
  await page.keyboard.press("Control+Shift+2");
  await expect(page.locator(".session-chip.active")).toHaveAttribute(
    "data-session-slot",
    ownerSlot,
  );
  await expect(lightbox).toBeVisible();

  await page.keyboard.press("Escape");
  await expect(lightbox).toHaveCount(0);
  await expect(preview.locator("span.embed-zoom .embed-zoom-btn")).toBeFocused();
  await page.keyboard.press("Control+Shift+2");
  await expect(page.locator(".session-chip.active")).toHaveAttribute(
    "data-session-slot",
    otherSlot,
  );

  await page.locator(`.session-chip[data-session-slot="${ownerSlot}"]`).click();
  await expect(preview.locator("img")).toBeVisible();
  await preview.locator("span.embed-zoom img").hover();
  await preview.locator("span.embed-zoom .embed-zoom-btn").click();
  await expect(lightbox).toBeFocused();

  // Native notification activation reaches the same session-opening path without a key event. A direct DOM
  // activation exercises that path despite the full-screen backdrop and must dismiss A's owned lightbox.
  await page
    .locator(`.session-chip[data-session-slot="${otherSlot}"]`)
    .evaluate((chip: HTMLElement) => chip.click());
  await waitForSessionSwitch(page, ownerSlot);
  await expect(lightbox).toHaveCount(0);
});

test.describe("source docs", () => {
  test.use({
    notionDoc: {
      title: "Zoomable Doc",
      markdown: `A picture: ![pic](${ZOOM_IMAGE_SRC})\n\n\`\`\`mermaid\ngraph LR\n  A --> B\n\`\`\`\n`,
    },
  });

  test("a source doc's embeds get the magnifier and open the lightbox from the shadow root", async ({
    page,
  }) => {
    await runCommand(page, "Open URL…");
    const input = page.locator(".url-prompt-input");
    await expect(input).toBeVisible();
    await input.fill("https://www.notion.so/Zoomable-Doc-1a2b3c4d5e6f7a8b9c0d1e2f3a4b5c6d");
    await input.press("Enter");

    // Playwright pierces the open shadow root the SourceView renders into.
    const source = page.locator(".editor-source");
    await expect(source.locator("img")).toBeVisible({ timeout: 15_000 });
    await expect(source.locator(".mermaid-rendered > svg")).toBeVisible({ timeout: 15_000 });
    // Node labels must be SVG <text>: HTML-in-<foreignObject> labels get stripped by the SVG-profile
    // sanitize, which once shipped diagrams with every label silently deleted.
    await expect(
      source.locator(".mermaid-rendered svg text", { hasText: "A" }).first(),
    ).toBeVisible();
    await expect(source.locator(".embed-zoom")).toHaveCount(2);

    await source.locator("span.embed-zoom img").hover();
    await source.locator("span.embed-zoom .embed-zoom-btn").click();
    const lightbox = page.locator(".embed-lightbox");
    await expect(lightbox.locator(".embed-lightbox-body img")).toBeVisible();
    await expect(lightbox.locator(".embed-lightbox-count")).toHaveText("1 / 2 (←/→)");
    await expect(lightbox).toBeFocused();
    await expect(page.locator(".editor-surface")).toHaveClass(/\bactive\b/);
    await page.keyboard.press("Escape");
    await expect(lightbox).toHaveCount(0);
  });
});
