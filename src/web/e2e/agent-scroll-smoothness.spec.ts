import { expect, type JSHandle, type Locator, type Page } from "@playwright/test";
import { anchorMovement, iPhone, readAnchor, test } from "./harness/agent-pane";
import { mockEditorOptions } from "./mock-host";

// The pane scrolls from the bottom, so rows first measured above the reader grow upward, off screen, and need no
// scroll correction. This drives the pane up at an exact constant rate through never-measured history and
// asserts the on-screen content tracks it without the pane ever writing the scroll position.

// Turns of prompt → collapsed tool activity → answer, so the range holds every entry shape the estimator
// guesses at, each guess wrong by a different amount.
const transcript = Array.from({ length: 150 }, (_, turn) => [
  {
    providerId: "acp",
    type: "user-message",
    turnId: `t${turn}`,
    itemId: `u-${turn}`,
    text: `Prompt ${turn}: please look into the thing and report back.`,
  },
  ...Array.from({ length: 4 }, (_, step) => ({
    providerId: "acp",
    type: "item-completed",
    turnId: `t${turn}`,
    itemId: `tool-${turn}-${step}`,
    itemType: "commandExecution",
    status: "completed",
    title: `grep -rn "thing" src/step${step}`,
    text: `src/file${step}.ts:${step * 7 + 3}: matched the thing`,
  })),
  {
    providerId: "acp",
    type: "item-completed",
    turnId: `t${turn}`,
    itemId: `a-${turn}`,
    itemType: "agentMessage",
    status: "completed",
    text: `### Answer ${turn}\n\n${Array.from(
      { length: (turn % 4) + 1 },
      (_, paragraph) =>
        `Paragraph ${paragraph + 1} of turn ${turn} with **formatted** content that wraps in the pane.`,
    ).join("\n\n")}`,
  },
]).flat();

test("scrolling back through never-measured history stays smooth", async ({ page, openPanes }) => {
  const { body } = await openPanes({ scroll: transcript });
  await expect(body).toBeVisible();
  await expect(page.getByText("Answer 149", { exact: true })).toBeVisible({ timeout: 60_000 });
  expect(await body.evaluate((element) => element.scrollTop)).toBe(0);

  // Scroll up one exact step per frame. Every tracked row must move by exactly that step: the pane owes
  // the reader the motion it was given, whatever it is measuring underneath.
  expect(await body.evaluate(scrollUpSteadily, { touch: false })).toEqual({
    corrections: 0,
    stutters: 0,
  });
});

test.use({
  launchOptions: {
    executablePath: process.env.WEAVIE_CHROMIUM,
    args: ["--enable-smooth-scrolling"],
  },
});

test.describe("native wheel scrolling", () => {
  test.use({ viewport: { width: 1000, height: 800 } });

  for (const smoothScrolling of [true, false]) {
    test(`wheel notches preserve their distance without overlapping history rows (smooth=${smoothScrolling})`, async ({
      page,
      openPanes,
    }) => {
      const { body, host } = await openPanes({
        "wheel-scroll": transcript.map((message) =>
          message.type === "user-message" ? { ...message, text: message.text.repeat(4) } : message,
        ),
      });
      host.publishHost("settings", "editorOptions", mockEditorOptions({ smoothScrolling }));
      await expect(page.getByText("Answer 149", { exact: true })).toBeVisible();
      const paint = await pauseAnimationClock(page);
      await page.clock.runFor(500);
      await paint.evaluate((afterPaint) => afterPaint());
      await body.hover();
      const overlaps: number[] = [];
      const distances: number[] = [];
      const movingFrames: number[] = [];
      for (let notch = 0; notch < 32; notch++) {
        const anchor = await body.evaluate(readAnchor);
        const record = (element: HTMLElement) => ({
          top: element.scrollTop, viewport: element.getBoundingClientRect().toJSON(), font: document.fonts.status,
          rows: [...element.querySelectorAll<HTMLElement>(".agent-virtual-row")].map(row=>[row.dataset.transcriptEntry, row.getBoundingClientRect().top, row.getBoundingClientRect().height, row.textContent?.slice(0,35)]),
        });
        await body.evaluate(() => { (globalThis as any).__wheelTrace=[]; });
        const before = await body.evaluate(record);
        const sample = await sampleWheelFrames(page, body, paint, [-120]);
        overlaps.push(sample.overlap);
        movingFrames.push(sample.frames);
        const movement = await body.evaluate(anchorMovement, anchor);
        distances.push(movement);
        if (Math.abs(movement-120)>1) console.log("WHEEL_EVIDENCE "+JSON.stringify({notch,anchor,movement,before,after:await body.evaluate(record), trace:await body.evaluate(()=> (globalThis as any).__wheelTrace)}));
      }
      const rapidAnchor = await body.evaluate(readAnchor);
      overlaps.push((await sampleWheelFrames(page, body, paint, [-120, -120, -120])).overlap);
      const rapidDistance = await body.evaluate(anchorMovement, rapidAnchor);
      expect(
        Math.abs(rapidDistance - 360),
        "rapid notches must retain accumulated distance",
      ).toBeLessThanOrEqual(1);
      overlaps.push((await sampleWheelFrames(page, body, paint, [-2000])).overlap);
      expect(
        Math.max(...overlaps),
        "visible transcript rows must never paint over each other",
      ).toBeLessThanOrEqual(1);
      expect(
        Math.max(...distances.map((distance) => Math.abs(distance - 120))),
        "every notch must move visible content the requested 120 pixels",
      ).toBeLessThanOrEqual(1);
      if (smoothScrolling)
        expect(Math.max(...movingFrames), "smooth scrolling must animate").toBeGreaterThan(3);
      const latest = page.getByRole("button", { name: "Jump to latest", exact: true });
      const bounds = await body.boundingBox();
      if (bounds === null) throw new Error("Agent scroll pane has no bounds");
      const clientWidth = await body.evaluate((element) => element.clientWidth);
      await page.mouse.move(bounds.x + clientWidth - 20, bounds.y + bounds.height / 2);
      await expect(page.locator(".agent-scroll-nav")).toHaveCSS("opacity", "1");
      // Keep the pending wheel and navigation in one task so the animation cannot finish
      // while Playwright waits for the button to become stable enough to click.
      await body.evaluate((element) => {
        element.dispatchEvent(
          new WheelEvent("wheel", { bubbles: true, cancelable: true, deltaY: -120 }),
        );
        const button = document.querySelector<HTMLButtonElement>(".agent-scroll-nav-latest");
        if (button === null) throw new Error("Jump to latest is unavailable");
        button.click();
      });
      await expect(latest).toBeHidden();
      await page.clock.runFor(200);
      await paint.evaluate((afterPaint) => afterPaint());
      expect(await body.evaluate((element) => -element.scrollTop)).toBeLessThanOrEqual(1);
      const fineMovement = await body.evaluate((element) => {
        const previous = element.scrollTop;
        for (let step = 0; step < 4; step++) {
          element.dispatchEvent(
            new WheelEvent("wheel", { bubbles: true, cancelable: true, deltaY: -0.25 }),
          );
        }
        return element.scrollTop - previous;
      });
      expect(fineMovement, "fractional input must accumulate immediately").toBe(-1);
    });
  }
});

async function pauseAnimationClock(page: Page): Promise<JSHandle<() => Promise<void>>> {
  const paint = await page.evaluateHandle(() => {
    const frame = window.requestAnimationFrame.bind(window);
    const defer = window.setTimeout.bind(window);
    // Native frames preserve ResizeObserver and paint ordering while animation time is controlled.
    return () => new Promise<void>((resolve) => frame(() => defer(resolve, 0)));
  });
  const time = new Date("2026-01-01T00:00:00Z");
  await page.clock.setFixedTime(time);
  await page.clock.pauseAt(time);
  await page.clock.setSystemTime(time);
  return paint;
}

async function sampleWheelFrames(
  page: Page,
  body: Locator,
  paint: JSHandle<() => Promise<void>>,
  deltas: number[],
): Promise<{ overlap: number; frames: number }> {
  const observation = await body.evaluateHandle((element) => {
    let received = 0;
    let overlap = 0;
    const offsets = new Set<number>();
    const wheel = () => received++;
    element.addEventListener("wheel", wheel);
    return {
      received: () => received,
      sample: () => {
        offsets.add(element.scrollTop);
        const viewport = element.getBoundingClientRect();
        const rows = Array.from(element.querySelectorAll<HTMLElement>(".agent-virtual-row"))
          .map((row) => row.getBoundingClientRect())
          .filter((row) => row.bottom > viewport.top && row.top < viewport.bottom)
          .sort((a, b) => a.top - b.top);
        for (let index = 1; index < rows.length; index++) {
          overlap = Math.max(overlap, rows[index - 1]!.bottom - rows[index]!.top);
        }
      },
      finish: () => {
        element.removeEventListener("wheel", wheel);
        return { overlap, frames: offsets.size };
      },
    };
  });
  try {
    for (const [index, delta] of deltas.entries()) {
      await page.mouse.wheel(0, delta);
      await expect.poll(() => observation.evaluate((sample) => sample.received())).toBe(index + 1);
    }
    for (let frame = 0; frame < 25; frame++) {
      await page.clock.runFor(16);
      await paint.evaluate((afterPaint) => afterPaint());
      await observation.evaluate((sample) => sample.sample());
    }
    return await observation.evaluate((sample) => sample.finish());
  } finally {
    await observation.evaluate((sample) => sample.finish());
    await observation.dispose();
  }
}

for (const preciseDelta of [-0.25, 0.25]) {
  test(`precision input ${preciseDelta < 0 ? "preserves" : "reverses"} a pending wheel gesture`, async ({
    page,
    openPanes,
  }) => {
    const { body } = await openPanes({
      "precision-transition": [
        {
          providerId: "acp",
          type: "item-completed",
          turnId: "t1",
          itemId: "a1",
          itemType: "agentMessage",
          status: "completed",
          text: `\`\`\`text\n${"A fully measured transcript line.\n".repeat(300)}\`\`\``,
        },
      ],
    });
    await expect(body.locator("code")).toContainText("A fully measured transcript line.");
    await body.evaluate((element) => {
      element.scrollTop = (element.clientHeight - element.scrollHeight) / 2;
    });
    await page.waitForTimeout(200);
    const movement = await body.evaluate(async (element, delta) => {
      const initial = element.scrollTop;
      for (const deltaY of [-120, delta]) {
        element.dispatchEvent(new WheelEvent("wheel", { deltaY, bubbles: true, cancelable: true }));
      }
      const immediate = element.scrollTop - initial;
      await new Promise<void>((resolve) => setTimeout(resolve, 160));
      return { immediate, settled: element.scrollTop - initial };
    }, preciseDelta);
    const expected = preciseDelta < 0 ? -120 + preciseDelta : preciseDelta;
    expect(Math.abs(movement.immediate - expected)).toBeLessThanOrEqual(0.5);
    expect(movement.settled).toBe(movement.immediate);
  });
}

// iOS WebKit cancels momentum when scrollTop is written, so nothing under a finger may correct the scroll
// position: rows first measured above the reader must not move it during the gesture or after it ends.
test.describe("touch scrolling on iOS", () => {
  test.use(iPhone);

  test("scrolling back through history under a touch keeps content still", async ({
    page,
    openPanes,
  }) => {
    const { body } = await openPanes({ "touch-scroll": transcript });
    await page.getByRole("button", { name: "Agent", exact: true }).click();
    await expect(page.getByText("Answer 149", { exact: true })).toBeVisible({ timeout: 60_000 });
    expect(await body.evaluate(scrollUpSteadily, { touch: true })).toEqual({
      corrections: 0,
      stutters: 0,
    });
  });
});

async function scrollUpSteadily(
  element: HTMLElement,
  options: { touch: boolean },
): Promise<{ corrections: number; stutters: number }> {
  const rate = 8;
  const descriptor = Object.getOwnPropertyDescriptor(Element.prototype, "scrollTop");
  if (descriptor?.get === undefined || descriptor.set === undefined) {
    throw new Error("scrollTop is not an accessor");
  }
  const read = descriptor.get;
  const write = descriptor.set;
  let corrections = 0;
  let stepping = false;
  // Count every way the pane can move the scroll position, so the guard below stays about whether
  // corrections happened at all rather than which API applies them.
  Object.defineProperty(element, "scrollTop", {
    configurable: true,
    get(): number {
      return read.call(this) as number;
    },
    set(value: number) {
      if (!stepping) {
        corrections += 1;
      }
      write.call(this, value);
    },
  });
  const scrollTo = element.scrollTo.bind(element);
  element.scrollTo = ((scrollOptions: ScrollToOptions) => {
    corrections += 1;
    scrollTo(scrollOptions);
  }) as typeof element.scrollTo;
  const deviations: number[] = [];
  const finger = [new Touch({ identifier: 1, target: element })];
  const touch = (type: string, touches: Touch[]): boolean =>
    element.dispatchEvent(new TouchEvent(type, { bubbles: true, touches, changedTouches: finger }));
  if (options.touch) {
    touch("touchstart", finger);
  }
  let previous: { id: string; top: number } | null = null;
  for (let frame = 0; frame < 500; frame++) {
    await new Promise<void>((resolve) => requestAnimationFrame(() => resolve()));
    const viewportTop = element.getBoundingClientRect().top;
    let highest: { id: string; top: number } | null = null;
    for (const row of document.querySelectorAll<HTMLElement>(".agent-virtual-row")) {
      const id = row.dataset.transcriptEntry;
      const top = row.getBoundingClientRect().top - viewportTop;
      if (id !== undefined && top >= 0 && (highest === null || top < highest.top)) {
        highest = { id, top };
      }
    }
    if (highest !== null && previous?.id === highest.id) {
      deviations.push(highest.top - previous.top - rate);
    }
    previous = highest;
    stepping = true;
    element.scrollTop -= rate;
    stepping = false;
  }
  if (options.touch) {
    // The gesture ends: whatever the pane deferred must not move the content either.
    const before = previous;
    touch("touchend", []);
    // A finger that never dragged releases as it lifts; the next frame renders and measures what it released.
    for (let frame = 0; frame < 2; frame++) {
      await new Promise<void>((resolve) => requestAnimationFrame(() => resolve()));
    }
    const row =
      before === null
        ? null
        : element.querySelector<HTMLElement>(`[data-transcript-entry="${CSS.escape(before.id)}"]`);
    if (before !== null && row !== null) {
      deviations.push(
        row.getBoundingClientRect().top - element.getBoundingClientRect().top - before.top - rate,
      );
    }
  }
  return {
    corrections,
    stutters: deviations.filter((deviation) => Math.abs(deviation) > 2).length,
  };
}
