import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Locator, Page } from "@playwright/test";
import type { WorkspaceSeed } from "./weavie-host";

// A 640×360 (16:9) 20s VP9 clip: a landscape video long enough to toggle playback mid-test.
const LANDSCAPE_WEBM = Buffer.from(
  "GkXfo59ChoEBQveBAULygQRC84EIQoKEd2VibUKHgQJChYECGFOAZwEAAAAAAATREU2bdLpNu4tTq4QVSalmU6yBoU27i1OrhBZUrmtTrIHWTbuMU6uEElTDZ1OsggElTbuMU6uEHFO7a1OsggS77AEAAAAAAABZAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAVSalmsCrXsYMPQkBNgIxMYXZmNjEuNy4xMDNXQYxMYXZmNjEuNy4xMDNEiYhA04gAAAAAABZUrmvKrgEAAAAAAABB14EBc8WITwYvpxVpXCucgQAitZyDdW5kiIEAhoVWX1ZQOYOBASPjg4Q7msoA4JKwggKAuoIBaJqBAlWwhFW5gQESVMNnQH9zc59jwIBnyJlFo4dFTkNPREVSRIeMTGF2ZjYxLjcuMTAzc3PaY8CLY8WITwYvpxVpXCtnyKVFo4dFTkNPREVSRIeYTGF2YzYxLjE5LjEwMSBsaWJ2cHgtdnA5Z8ihRaOIRFVSQVRJT05Eh5MwMDowMDoyMC4wMDAwMDAwMDAAH0O2dUEu54EAo0CHgQAAgIJJg0IAJ/AWdgA4JBwZcBAAiGIMw/oq+keH/RV7QC5Z7gAAAAAAMmb2a/sa0OXhN7Jgu1uJJO4OQg+jicmA+EH0czNnKjiOFNZhHzUlAc8PhCxCGgQh4dAAZxzQJBG8FQwBw7HFC0fecJU45/BR6dLoE+sROef3U1P4JvTHg6Z50ytQo5+BA+gAhgBAkhwAX+EAAgBg1YAAAAAABFpnF1BaZxdQo56BB9AAhgBAkhwAXwEAAYBgAAAAAAAEWmcXUFpnF1CjnoELuACGAECSHABf4QABgGAAAAAAAARaZxdQWmcXUKOegQ+gAIYAQJIcAF3BAAGAYAAAAAAABFpnF1BaZxdQo56BE4gAhgBAkhwAX+EAAYBgAAAAAAAEWmcXUFpnF1AfQ7Z1QMTnghdwo56BAAAAhgBAkhwAXwEAAYBgAAAAAAAEWmcXUFpnF1CjnoED6ACGAECSHABf4QABgGAAAAAAAARaZxdQWmcXUKOegQfQAIYAQJIcAFuBAAGAYAAAAAAABFpnF1BaZxdQo56BC7gAhgBAkhwAX+EAAYBgAAAAAAAEWmcXUFpnF1CjnoEPoACGAMCSHABbgQABgGAAAAAAAARaZxdQWmcXUKOegROIAIYAQJIcAF/hAAGAYAAAAAAABFpnF1BaZxdQH0O2dUDE54Iu4KOegQAAAIYAQJIcAF3BAAGAYAAAAAAABFpnF1BaZxdQo56BA+gAhgBAkhwAX+EAAYBgAAAAAAAEWmcXUFpnF1CjnoEH0ACGAECSHABfAQABgGAAAAAAAARaZxdQWmcXUKOegQu4AIYAQJIcAF/hAAGAYAAAAAAABFpnF1BaZxdQo56BD6AAhgBAkhwAW4EAAYBgAAAAAAAEWmcXUFpnF1CjnoETiACGAECSHABf4QABgGAAAAAAAARaZxdQWmcXUB9DtnXE54JGUKOegQAAAIYAQJIcAF8BAAGAYAAAAAAABFpnF1BaZxdQo56BA+gAhgBAkhwAX+EAAYBgAAAAAAAEWmcXUFpnF1AcU7trkbuPs4EAt4r3gQHxggGq8IED",
  "base64",
);

/** A 1600×800 two-colour PNG, red left quarter on blue: it renders fitted, and the band shows which way it's turned. */
export const LANDSCAPE_PNG = Buffer.from(
  "iVBORw0KGgoAAAANSUhEUgAABkAAAAMgAQMAAABBDjwZAAAABlBMVEXgQDAgYMDdL+1SAAACi0lEQVR42u3PMQEAAAgDoPUvrRl26QENSGrzUkRERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERERETuLERsBp4QIMA2AAAAAElFTkSuQmCC",
  "base64",
);

/** Seeds landscape.png (1600×800) and landscape.webm (640×360) into the workspace. */
export const landscapeMedia: WorkspaceSeed = {
  run: async (workspace) => {
    await writeFile(join(workspace, "landscape.png"), LANDSCAPE_PNG);
    await writeFile(join(workspace, "landscape.webm"), LANDSCAPE_WEBM);
  },
};

/** Whether the browser holds fullscreen for the whole document, as media fullscreen requests it. */
export function documentFullscreen(page: Page): Promise<boolean> {
  return page.evaluate(() => document.fullscreenElement === document.documentElement);
}

/** The rendered media picture against its pane, in screen pixels. */
async function picture(pane: Locator) {
  const content = pane.locator(".editor-media-content");
  const [outer, box, media] = await Promise.all([
    pane.boundingBox(),
    content.boundingBox(),
    content.evaluate((element) => {
      const video = element instanceof HTMLVideoElement ? element : null;
      const image = element as HTMLImageElement;
      const turned = new DOMMatrix(getComputedStyle(element.parentElement!).transform).b !== 0;
      const size = [
        video?.videoWidth ?? image.naturalWidth,
        video?.videoHeight ?? image.naturalHeight,
      ];
      const [width, height] = turned ? size.reverse() : size;
      return { video: video !== null, turned, width: width!, height: height! };
    }),
  ]);
  if (outer === null || box === null) throw new Error("media pane or content is not rendered");
  const fit = Math.min(outer.width / media.width, outer.height / media.height);
  return {
    outer,
    box,
    drawn: box.width / media.width,
    fitted: media.video ? fit : Math.min(1, fit),
    ...media,
  };
}

/** How far the media picture is zoomed past its fit and moved off the pane's center, and whether it is turned. */
export async function zoomView(
  pane: Locator,
): Promise<{ scale: number; x: number; y: number; turned: boolean }> {
  const { outer, box, drawn, fitted, turned } = await picture(pane);
  // Past the 1/64px steps of layout; adding 0 turns -0 into 0, which `toEqual` tells apart.
  const round = (value: number, places: number) => Number(value.toFixed(places)) + 0;
  return {
    scale: round(drawn / fitted, 2),
    x: round(box.x + box.width / 2 - outer.x - outer.width / 2, 1),
    y: round(box.y + box.height / 2 - outer.y - outer.height / 2, 1),
    turned,
  };
}

/** The unzoomed, unturned view. */
export const FITTED = { scale: 1, x: 0, y: 0, turned: false };

/**
 * The rendered media picture against the pane. A quarter turn fits it inside the pane, filling one axis unless that
 * would enlarge an image past its natural size (`natural`).
 */
export async function renderedFit(pane: Locator): Promise<{
  portrait: boolean;
  fillsAnAxis: boolean;
  fitsInside: boolean;
  natural: boolean;
}> {
  const { outer, box: inner, drawn, width, height } = await picture(pane);
  return {
    portrait: inner.height > inner.width,
    fillsAnAxis:
      Math.abs(inner.width - outer.width) < 1.5 || Math.abs(inner.height - outer.height) < 1.5,
    fitsInside: inner.width <= outer.width + 1.5 && inner.height <= outer.height + 1.5,
    natural: Math.abs(drawn - 1) * Math.max(width, height) < 1.5,
  };
}
