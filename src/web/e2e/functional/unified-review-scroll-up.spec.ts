import { execFileSync } from "node:child_process";
import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Page } from "@playwright/test";
import { expect, test } from "../harness/fixtures";
import { appliedEdit, jumpToReviewFile } from "../harness/review";

// Scattered one-line edits give each file twenty hunks, each with its own context and gap band, so its real height
// is several screens past the estimate its section reserves before its editor reports one.
const FILES = 6;
const names = Array.from({ length: FILES }, (_, file) => `scattered${file}.ts`);
const base = (file: number): string[] =>
  Array.from({ length: 300 }, (_, line) => `export const f${file}_${line} = ${line};`);
const edited = (file: number): string =>
  base(file)
    .map((text, line) => (line % 15 === 7 ? text.replace(/;$/, " + 1;") : text))
    .join("\n");

const slow = new WeakMap<Page, (on: boolean) => void>();

test.use({
  workspaceSeed: {
    run: async (workspace: string) => {
      await Promise.all(
        names.map((name, file) => writeFile(join(workspace, name), base(file).join("\n"))),
      );
      execFileSync("git", ["add", "-A"], { cwd: workspace });
      execFileSync("git", ["commit", "-q", "-m", "baseline"], { cwd: workspace });
    },
  },
  fakeScript: { steps: names.flatMap((name, file) => appliedEdit(name, edited(file))) },
  preNavigate: {
    // A slow link: every host message arrives late, in order, so an editor reports its height after its section
    // first measured against the estimate — the late height that used to jump the view while scrolling up.
    async run(page) {
      let delay = 0;
      slow.set(page, (on) => {
        delay = on ? 300 : 0;
      });
      await page.routeWebSocket("**/*", (socket) => {
        const server = socket.connectToServer();
        server.onMessage((data) => {
          if (delay === 0) socket.send(data);
          else setTimeout(() => socket.send(data), delay);
        });
      });
    },
  },
});

test("scrolling up into files whose heights arrive late keeps the visible lines in place", async ({
  page,
}) => {
  const review = page.locator(".editor-empty-review");
  await expect(review).toContainText(`${FILES}`);
  await review.click();
  await jumpToReviewFile(page, names[FILES - 1]!);
  const firstChange = page.locator(".unified-review-file .view-line", {
    hasText: `f${FILES - 1}_7 =`,
  });
  await expect(firstChange).toBeVisible();
  await expect(firstChange).toBeInViewport();
  const diffs = (await page.locator(".unified-review-diffs").boundingBox())!;
  await page.mouse.move(diffs.x + diffs.width / 2, diffs.y + diffs.height / 2);

  const track = await page.evaluateHandle(() => {
    const viewport = document.querySelector(".unified-review-diffs")!;
    const frames: Map<string, number>[] = [];
    const events: {dt:number, y:number}[] = [];
    const poses: { t:number, top:number, lastInput:number, files:string }[] = [];
    viewport.addEventListener("wheel", (e) => events.push({dt:performance.now(),y:(e as WheelEvent).deltaY}), {capture:true});
    let running = true;
    const sample = (): void => {
      if (!running) return;
      const box = viewport.getBoundingClientRect();
      const lines = new Map<string, number>();
      for (const editor of viewport.querySelectorAll(".unified-review-editor-viewport")) {
        if (!editor.checkVisibility({ visibilityProperty: true })) continue;
        for (const line of editor.querySelectorAll(".view-line")) {
          const rect = line.getBoundingClientRect();
          if (rect.top >= box.top && rect.bottom <= box.bottom)
            lines.set(line.textContent!, rect.top);
        }
      }
      poses.push({t:performance.now(),top:Number(viewport.querySelector('[aria-valuenow]')?.getAttribute('aria-valuenow')),lastInput:events.length,files:[...viewport.querySelectorAll<HTMLElement>(".unified-review-file")].map(s=>s.dataset.index+":"+Math.round(s.getBoundingClientRect().top)+"/"+Math.round(s.getBoundingClientRect().height)).join(",")});
      frames.push(lines);
      requestAnimationFrame(sample);
    };
    requestAnimationFrame(sample);
    return {
      // The largest frame-to-frame move of a line on screen in both frames, and frames that share no line at all.
      finish: (fileMarker: string) => {
        running = false;
        let largest = 0;
        let teleports = 0; const outliers:any[]=[]; let maxIndex=0;let lineText="";
        for (let i = 1; i < frames.length; i++) {
          const before = frames[i - 1]!;
          const after = frames[i]!;
          if (before.size === 0 || after.size === 0) continue;
          let shared = 0;
          for (const [text, top] of after) {
            const previous = before.get(text);
            if (previous === undefined) continue;
            shared++;
            if(Math.abs(top-previous)>largest){largest=Math.abs(top-previous);maxIndex=i;lineText=text;}
          }
          if (shared === 0) teleports++;
        }
        const crossedFile = frames.some((lines) =>
          [...lines.keys()].some((text) => text.includes(fileMarker)),
        );
        return { largest, teleports, crossedFile, frames: frames.length, around:poses.slice(Math.max(maxIndex-2,0),maxIndex+2),lineText};
      },
    };
  });

  slow.get(page)!(true);
  for (let notch = 0; notch < 40; notch++) {
    await page.mouse.wheel(0, -120);
    await page.waitForTimeout(80);
  }
  await page.waitForTimeout(1_000);
  slow.get(page)!(false);
  const result = await track.evaluate(
    (tracker, marker) => tracker.finish(marker),
    `f${FILES - 2}_`,
  );

  console.log("SCROLL OBSERVATION",JSON.stringify(result));
  expect(result.crossedFile).toBe(true);
  expect(result.frames).toBeGreaterThan(30);
  // A wheel glide moves lines well under a viewport per frame; a missed height correction moves them by the
  // whole correction, often off screen entirely.
  expect(result.teleports).toBe(0);
  expect(result.largest).toBeLessThan(200);
});
