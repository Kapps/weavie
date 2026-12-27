import { openFile, openSearch, runCommand } from "../harness/actions";
import { iconsOffText } from "../harness/alignment";
import { expect, test } from "../harness/fixtures";
import {
  documentFullscreen,
  FITTED,
  landscapeMedia,
  renderedFit,
  zoomView,
} from "../harness/media-fixtures";

test.use({ workspaceSeed: landscapeMedia });

// Image tabs zoom toward the cursor, pan when zoomed, reset on `0`, toggle fit ↔ 2× on double-click, and a
// quarter turn refits the image so it fills the pane along the swapped axis.
test("an image tab wheel-zooms, pans, resets, double-click zooms, and rotates to fit", async ({
  page,
}) => {
  await openFile(page, "landscape.png");
  const pane = page.locator(".editor-media");
  await expect(pane.locator("img")).toHaveJSProperty("naturalWidth", 1600);
  await expect.poll(() => zoomView(pane)).toEqual(FITTED);
  const box = (await pane.boundingBox())!;
  const center = { x: box.x + box.width / 2, y: box.y + box.height / 2 };

  // Zooming toward an off-center cursor enlarges the image and shifts it so that point stays put.
  await page.mouse.move(center.x + 100, center.y);
  await page.mouse.wheel(0, -600);
  await expect.poll(async () => (await zoomView(pane)).scale).toBeGreaterThan(1);
  await expect(pane).toHaveClass(/\bzoomed\b/);
  await expect(pane.locator(".editor-media-hint")).toContainText("× — drag to pan, 0 resets");
  const zoomed = await zoomView(pane);
  expect(zoomed.x).toBeLessThan(0);

  await page.mouse.down();
  await page.mouse.move(center.x + 180, center.y + 40, { steps: 4 });
  await page.mouse.up();
  const panned = await zoomView(pane);
  expect(panned.scale).toBe(zoomed.scale);
  expect(panned.x - zoomed.x).toBeCloseTo(80, 0);
  expect(panned.y - zoomed.y).toBeCloseTo(40, 0);

  await expect(pane).toBeFocused();
  await page.keyboard.press("0");
  await expect.poll(() => zoomView(pane)).toEqual(FITTED);
  await expect(pane.locator(".editor-media-hint")).toHaveCount(0);
  await page.keyboard.press("+");
  await expect.poll(async () => (await zoomView(pane)).scale).toBeCloseTo(1.25);
  await page.keyboard.press("-");
  await expect.poll(async () => (await zoomView(pane)).scale).toBeCloseTo(1);

  await page.mouse.dblclick(center.x, center.y);
  await expect.poll(async () => (await zoomView(pane)).scale).toBe(2);
  await page.mouse.dblclick(center.x, center.y);
  await expect.poll(async () => (await zoomView(pane)).scale).toBe(1);

  // A quarter turn swaps the axes: the landscape image renders portrait, filling one pane axis.
  const rotateButton = pane.getByRole("button", { name: "Rotate 90°" });
  await expect(rotateButton).toHaveAttribute("title", "Rotate 90°");
  await rotateButton.click();
  await expect.poll(async () => (await zoomView(pane)).turned).toBe(true);
  const fitted = { portrait: true, fillsAnAxis: true, fitsInside: true, natural: false };
  expect(await renderedFit(pane)).toEqual(fitted);

  // The button turns with the media; turning twice restores it, and a double-click never reaches the pane's
  // fit ↔ 2× toggle.
  await rotateButton.click();
  await rotateButton.click();
  await rotateButton.dispatchEvent("dblclick");
  await expect.poll(() => renderedFit(pane)).toEqual(fitted);
  await expect(pane).not.toHaveClass(/\bzoomed\b/);

  // Zoom still works on the rotated view, and `0` resets the zoom but keeps the rotation.
  await page.mouse.move(center.x, center.y);
  await page.mouse.wheel(0, -400);
  await expect.poll(async () => (await renderedFit(pane)).fitsInside).toBe(false);
  await pane.focus();
  await page.keyboard.press("0");
  await expect.poll(() => renderedFit(pane)).toEqual(fitted);

  // The palette command turns it back to the fitted landscape view.
  await runCommand(page, "Rotate Media");
  await expect.poll(() => zoomView(pane)).toEqual(FITTED);
  expect((await renderedFit(pane)).portrait).toBe(false);
});

// A small image rotates without enlarging past its natural size.
test("rotating a small image keeps it at its natural size", async ({ page }) => {
  await openFile(page, "pixel.png");
  const pane = page.locator(".editor-media");
  await expect(pane.locator("img")).toHaveJSProperty("naturalWidth", 8);
  await pane.getByRole("button", { name: "Rotate 90°" }).click();
  await expect.poll(async () => (await zoomView(pane)).turned).toBe(true);
  expect(await renderedFit(pane)).toMatchObject({ natural: true, fitsInside: true });
});

// Media fullscreen leaves focus free: the palette opens over it, and going to another pane or a tool panel ends
// it with the destination clickable, whether or not the editor pane was itself fullscreened.
test("media fullscreen sits under the palette and ends on leaving the editor pane", async ({
  page,
}) => {
  await openFile(page, "landscape.png");
  const pane = page.locator(".editor-media");
  const agent = page.locator('.terminal-surface[data-kind="terminal:claude"]');
  await expect(pane.locator("img")).toHaveJSProperty("naturalWidth", 1600);
  for (const paneFullscreen of [false, true]) {
    if (paneFullscreen) {
      await pane.focus();
      await runCommand(page, "Toggle Fullscreen Pane");
      await expect(agent).toBeHidden();
    }
    await pane.getByRole("button", { name: "Fullscreen" }).click();
    await expect(pane).toHaveClass(/\bfullscreen\b/);
    await expect.poll(() => documentFullscreen(page)).toBe(true);

    await page.keyboard.press("ControlOrMeta+Shift+p");
    await expect(page.locator(".tb-omnibar-input")).toBeFocused();
    await page.locator(".tb-omnibar-input").click({ trial: true });
    await page.keyboard.press("Escape");

    await page.keyboard.press("Control+1");
    await expect(pane).not.toHaveClass(/\bfullscreen\b/);
    await expect.poll(() => documentFullscreen(page)).toBe(false);
    await expect(agent.locator(".xterm-helper-textarea")).toBeFocused();
    await agent.locator(".xterm-screen").click();
  }

  // From the fullscreened agent pane the command arrives at the editor; a tool panel taking focus ends it.
  await runCommand(page, "Toggle Media Fullscreen");
  await expect(pane).toHaveClass(/\bfullscreen\b/);
  await expect(pane).toBeFocused();
  await openSearch(page);
  await expect(pane).not.toHaveClass(/\bfullscreen\b/);
  await page.locator(".search-input").click({ trial: true });
});

// Double-clicking a video zooms it, so the clicks it is made of leave playback and the frame on screen as they were.
test("double-click zoom leaves a paused, ended or playing video as it was", async ({ page }) => {
  await openFile(page, "landscape.webm");
  const pane = page.locator(".editor-media");
  const video = pane.locator("video");
  await expect.poll(() => video.evaluate((element) => element.readyState)).toBeGreaterThan(0);
  const state = () => video.evaluate(({ paused, currentTime }) => ({ paused, time: currentTime }));
  // The held press gives the first click time to play before the second one lands.
  const doubleClick = () => video.dblclick({ delay: 120 });

  for (const [from, scale] of [
    [4, 2],
    [Number.POSITIVE_INFINITY, 1],
  ] as const) {
    const time = await video.evaluate(async (element, at) => {
      element.pause();
      const seeked = new Promise((resolve) =>
        element.addEventListener("seeked", resolve, { once: true }),
      );
      element.currentTime = Math.min(at, element.duration);
      await seeked;
      return element.currentTime;
    }, from);
    await doubleClick();
    await expect.poll(async () => (await zoomView(pane)).scale).toBe(scale);
    expect(await state()).toEqual({ paused: true, time });
  }

  await video.click();
  await expect.poll(async () => (await state()).paused).toBe(false);
  await doubleClick();
  await expect.poll(async () => (await zoomView(pane)).scale).toBe(2);
  await expect.poll(async () => (await state()).paused).toBe(false);
});

// A video far smaller than the screen it fills still reaches the full factor.
test("a tiny video zooms to 8× on a 4K screen", async ({ page }) => {
  await openFile(page, "clip.webm");
  const pane = page.locator(".editor-media");
  await page.setViewportSize({ width: 3840, height: 2160 });
  await pane.getByRole("button", { name: "Fullscreen" }).click();
  await expect.poll(async () => (await renderedFit(pane)).fillsAnAxis).toBe(true);
  expect((await pane.boundingBox())!.height).toBe(2160);
  await pane.focus();
  for (let press = 0; press < 10; press++) await page.keyboard.press("+");
  await expect.poll(() => zoomView(pane)).toEqual({ ...FITTED, scale: 8 });
});

// The pane's own playback bar plays, pauses, and seeks at 1×, zoomed, and rotated; fullscreen keeps the rotation.
test("a video tab plays through its own controls, zoomed and rotated, and fullscreen keeps the turn", async ({
  page,
}) => {
  await openFile(page, "landscape.webm");
  const pane = page.locator(".editor-media");
  const video = pane.locator("video");
  await expect.poll(() => video.evaluate((element) => element.readyState)).toBeGreaterThan(0);
  await expect(video).not.toHaveAttribute("controls");
  await video.evaluate((element) => element.pause());
  const paused = () => video.evaluate((element) => element.paused);
  const play = pane.getByRole("button", { name: "Play" });
  const pause = pane.getByRole("button", { name: "Pause" });
  expect(await iconsOffText(pane.locator(".editor-media-controls"))).toEqual([]);

  await play.click();
  await expect.poll(paused).toBe(false);
  await pause.click();
  await expect.poll(paused).toBe(true);
  await pane.focus();
  await page.keyboard.press(" ");
  await expect.poll(paused).toBe(false);
  await page.keyboard.press(" ");
  await expect.poll(paused).toBe(true);
  await video.click();
  await expect.poll(paused).toBe(false);
  // The bars above and below the picture are part of it.
  await pane.click({ position: { x: 40, y: 40 } });
  await expect.poll(paused).toBe(true);

  await video.hover();
  await page.mouse.wheel(0, -300);
  await expect(pane).toHaveClass(/\bzoomed\b/);
  const before = await zoomView(pane);
  await play.click();
  await pause.click();
  await expect.poll(paused).toBe(true);
  expect(await zoomView(pane)).toEqual(before);

  // Dragging the zoomed video pans it; the click that ends the drag leaves playback alone.
  const picture = (await pane.boundingBox())!;
  const middle = { x: picture.x + picture.width / 2, y: picture.y + picture.height / 2 };
  await page.mouse.move(middle.x, middle.y);
  await page.mouse.down();
  await page.mouse.move(middle.x + 60, middle.y + 60, { steps: 4 });
  await page.mouse.up();
  expect((await zoomView(pane)).x - before.x).toBeCloseTo(60, 0);
  expect(await paused()).toBe(true);
  // The bar the drag pulled into view plays it like the rest.
  await pane.click({ position: { x: 40, y: 30 } });
  await expect.poll(paused).toBe(false);
  await video.click();
  await expect.poll(paused).toBe(true);
  await pane.focus();
  await page.keyboard.press("0");

  await pane.getByRole("button", { name: "Rotate 90°" }).click();
  await expect.poll(async () => (await zoomView(pane)).turned).toBe(true);
  const fit = { portrait: true, fitsInside: true, fillsAnAxis: true, natural: false };
  expect(await renderedFit(pane)).toEqual(fit);
  await expect(pane).not.toHaveClass(/\bfullscreen\b/);

  // The turned seek bar runs top to bottom: a press two-thirds down seeks two-thirds in.
  const seek = (await pane.getByRole("slider", { name: "Seek" }).boundingBox())!;
  expect(seek.height).toBeGreaterThan(seek.width);
  await page.mouse.click(seek.x + seek.width / 2, seek.y + (seek.height * 2) / 3);
  await expect
    .poll(() => video.evaluate((element) => element.currentTime / element.duration))
    .toBeCloseTo(2 / 3, 1);

  // Space on a focused control presses it rather than toggling playback.
  await pane.getByRole("button", { name: "Fullscreen" }).focus();
  await page.keyboard.press(" ");
  expect(await paused()).toBe(true);
  await expect.poll(() => documentFullscreen(page)).toBe(true);
  await expect.poll(() => renderedFit(pane)).toEqual(fit);
  expect((await zoomView(pane)).turned).toBe(true);
  await pane.getByRole("button", { name: "Exit fullscreen" }).click();
  await expect.poll(() => documentFullscreen(page)).toBe(false);
  await expect(pane).not.toHaveClass(/\bfullscreen\b/);
  // Flaked 2026-11-07 19:04 and 19:14 UTC (Linux shard 7; palette input never focused on the last command):
  // https://github.com/Kapps/weavie/actions/runs/42402842992 and .../42403834090. The `fullscreen` class is
  // only the pane's own signal; the browser grants the request ~100ms later, so Escape and the "no
  // fullscreenElement" check ran before it and the late grant churned focus under the opening palette.
  // Fixed by waiting for the grant before leaving fullscreen.
  await runCommand(page, "Toggle Media Fullscreen");
  await expect(pane).toHaveClass(/\bfullscreen\b/);
  await expect.poll(() => documentFullscreen(page)).toBe(true);
  await pane.focus();
  await page.keyboard.press("Escape");
  await expect(pane).not.toHaveClass(/\bfullscreen\b/);
  await expect.poll(() => documentFullscreen(page)).toBe(false);

  await runCommand(page, "Rotate Media");
  expect((await renderedFit(pane)).portrait).toBe(false);
});
