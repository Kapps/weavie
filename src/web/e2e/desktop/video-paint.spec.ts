import { execFileSync } from "node:child_process";
import { readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { expect } from "@playwright/test";
import { test } from "./fixture";
import { withFileOpen, withServer } from "./page";

// A 320×180 20 s H.264 clip, all green: macOS plays MP4 through its own player, unlike WebM.
const GREEN_MP4 = Buffer.from(
  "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",
  "base64",
);

// How many of the screen's pixels are the clip's green, which the display's color profile shifts.
function greenPixels(path: string): number {
  execFileSync("screencapture", ["-x", "-tbmp", path]);
  const file = readFileSync(path);
  const step = file.readUInt16LE(28) / 8;
  let green = 0;
  for (let at = file.readUInt32LE(10); at + 2 < file.length; at += step)
    if (file[at]! < 90 && file[at + 1]! > 160 && file[at + 2]! < 90) green++;
  return green;
}

// WebKit on macOS 27.0–27.2 can drop a video's layer while it plays on, so only the painted screen shows it.
test("a video keeps its picture after macOS has read a frame of it", async ({ desktop }, info) => {
  test.skip(process.platform !== "darwin", "Reads the painted screen through screencapture.");
  const green: Record<string, number> = {};
  const done = Promise.withResolvers<void>();
  await withServer(
    (req, res) => {
      const step = req.url!.slice(1);
      green[step] = greenPixels(info.outputPath(`${step}.bmp`));
      res.end();
      if (step === "replayed") done.resolve();
    },
    async (origin) => {
      const app = await desktop((workspace) => {
        writeFileSync(join(workspace, "green.mp4"), GREEN_MP4);
        return withFileOpen(
          workspace,
          "green.mp4",
          `
          const video = await until(() => query('.editor-media-chrome') && query('video.editor-media-content'));
          const paint = async (step) => {
            const from = video.currentTime;
            await until(() => video.currentTime > from + 0.5);
            await fetch(${JSON.stringify(origin)} + '/' + step);
          };
          await paint('opened');
          video.pause();
          // Live Text reads a frame this way when the mouse rests on a paused video.
          document.createElement('canvas').getContext('2d').drawImage(video, 0, 0);
          await video.play();
          await paint('replayed');
        `,
        );
      });
      await Promise.race([done.promise, app.exited]);
    },
  );
  expect.soft(green.opened).toBeGreaterThan(50_000);
  expect(green.replayed).toBeGreaterThan(50_000);
});
