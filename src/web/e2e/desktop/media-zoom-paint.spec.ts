import { writeFileSync } from "node:fs";
import { join } from "node:path";
import { expect } from "@playwright/test";
import { test } from "./fixture";
import { paintedBelow, windowEvent, withServer } from "./page";

// A 2048×3200 1-bit BMP of 4px red and blue checks: too fine to tell apart when fitted, plain at 8×.
function checks(): Buffer {
  const [width, height, start] = [2048, 3200, 62];
  const file = Buffer.alloc(start + (width / 8) * height);
  file.write("BM");
  file.writeUInt32LE(file.length, 2);
  file.writeUInt32LE(start, 10);
  file.writeUInt32LE(40, 14);
  file.writeInt32LE(width, 18);
  file.writeInt32LE(height, 22);
  file.writeUInt16LE(1, 26);
  file.writeUInt16LE(1, 28);
  file.writeUInt32LE(0xff0000, 54);
  file.writeUInt32LE(0x0000ff, 58);
  for (let row = 0; row < height; row++)
    file.fill(row & 4 ? 0x0f : 0xf0, start + (row * width) / 8, start + ((row + 1) * width) / 8);
  return file;
}

// The share of the picture's pixels that are plain red or blue (stretched after drawing, it is all mixtures), and
// its color changes across for each one down (1 while the checks are square).
function measure(pixels: Buffer, screenWidth: number): { sharp: number; square: number } {
  // 1 where red is stronger, -1 where blue is, 0 outside the picture.
  const side = (at: number) => {
    const [red, green, blue] = [pixels[at]!, pixels[at + 1]!, pixels[at + 2]!];
    return green > 8 || Math.abs(red + blue - 255) > 8 ? 0 : Math.sign(red - blue);
  };
  let [picture, plain, across, down] = [0, 0, 0, 0];
  for (let at = 0; at + 3 * screenWidth < pixels.length; at += 3) {
    const here = side(at);
    if (here === 0) continue;
    picture++;
    if (Math.min(pixels[at]!, pixels[at + 2]!) < 8) plain++;
    if (side(at + 3) === -here) across++;
    if (side(at + 3 * screenWidth) === -here) down++;
  }
  expect(picture).toBeGreaterThan(50_000);
  return { sharp: plain / picture, square: across / down };
}

// WebKitGTK draws an element on its own layer at 1×, so only the painted screen shows whether zooming stretches it.
test("a zoomed image stays sharp and in proportion when it gets a layer of its own", async ({
  desktop,
}, info) => {
  test.skip(process.platform !== "linux", "Reads the painted screen through X.");
  const measured: Record<string, ReturnType<typeof measure>> = {};
  const done = Promise.withResolvers<void>();
  await withServer(
    async (req, res) => {
      const [, change, color, screenWidth] = req.url!.split("/");
      measured[change!] = measure(await paintedBelow(color!, info), Number(screenWidth));
      res.end();
      if (change === "layer") done.resolve();
    },
    async (origin) => {
      const app = await desktop((workspace) => {
        writeFileSync(join(workspace, "checks.bmp"), checks());
        return `
        if (self === top) addEventListener('load', async () => {
          if (location.pathname === '/welcome.html') {
            ${windowEvent("menu", `{action: 'open-recent', key: ${JSON.stringify(workspace)}}`)}
            return;
          }
          const until = async (find) => {
            for (;;) {
              const found = find();
              if (found) return found;
              await new Promise((resolve) => setTimeout(resolve, 20));
            }
          };
          const query = (selector) => document.querySelector(selector);
          await until(() => query('.editor[data-ready="true"]') && !query('#splash'));
          const input = query('.tb-omnibar-input');
          input.focus();
          input.click();
          input.value = 'checks.bmp';
          input.dispatchEvent(new Event('input', { bubbles: true }));
          const row = await until(() => [...document.querySelectorAll('.tb-omnibar-row')]
            .find((row) => row.textContent.includes('checks.bmp')));
          row.dispatchEvent(new MouseEvent('mousedown', { bubbles: true, button: 0 }));
          const pane = await until(() => query('.editor-media-chrome') && query('.editor-media'));
          // Two points off the center leave the picture between pixels.
          const { x, y } = pane.getBoundingClientRect();
          for (const [deltaY, at] of [[-300, 210], [-2000, 330]])
            pane.dispatchEvent(new WheelEvent('wheel', { deltaY, clientX: x + at, clientY: y + at, bubbles: true }));
          document.body.insertAdjacentHTML('beforeend',
            '<div style="position:fixed;inset:0 0 auto;height:8px;z-index:2147483647"></div>');
          const strip = document.body.lastElementChild;
          const paint = async (change, color, apply) => {
            apply();
            await new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve)));
            strip.style.background = '#' + color;
            await fetch(${JSON.stringify(origin)} + '/' + change + '/' + color + '/' + screen.width * devicePixelRatio);
          };
          await paint('zoomed', '00ff01', () => {});
          await paint('dot', '01ff00', () => query('.session-chip .session-status').classList.add('status-working'));
          await paint('layer', '01ff01', () => { query('.editor-media-zoom').style.willChange = 'transform'; });
        });
      `;
      });
      await Promise.race([done.promise, app.exited]);
    },
  );
  for (const change of ["zoomed", "dot", "layer"]) {
    // 0.58 on whole pixels, 0.43 between them, 0 when stretched.
    expect.soft(measured[change]!.sharp, change).toBeGreaterThan(0.5);
    expect.soft(measured[change]!.square, change).toBeCloseTo(1, 1);
  }
});
