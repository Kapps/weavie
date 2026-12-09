import { expect, type Page } from "@playwright/test";
import {
  type AgentPane,
  agentTurns,
  type OpenPanes,
  publishDelta,
  test,
  wheelUp,
} from "./harness/agent-pane";
import {
  deferredPhase,
  describeSample,
  frames,
  measureRender,
  type RenderSample,
} from "./harness/render-budget";

// Render budgets for the agent pane, asserted as counts of layout-forcing reads, never as time. A scroll frame
// may read only the scroll position its listener is handed; output costs a constant per update. Run: pnpm e2e:perf.
const FRAMES = 60;
const UPDATES = 20;
// Keeping the reader still costs one scroll write per update, counted with the reads.
const READS_PER_UPDATE = 1;
const STYLE_LOOKUPS_PER_NOTCH = 6;

const history = agentTurns(60);

test.describe.configure({ timeout: 120_000 });
test.use({ trace: { mode: "retain-on-failure", snapshots: false } });

async function openPane(page: Page, openPanes: OpenPanes, name: string): Promise<AgentPane> {
  await deferredPhase.run(page);
  const pane = await openPanes({ [name]: history });
  await expect(page.getByText("Answer 59", { exact: true })).toBeVisible();
  return pane;
}

// Streams small deltas into a live reply, waiting for each to render.
async function stream(pane: AgentPane, count: number, itemId: string): Promise<void> {
  for (let step = 0; step < count; step++) {
    const index = publishDelta(pane, itemId);
    await pane.page.waitForFunction(
      (text) => document.querySelector(".agent-body")?.textContent?.includes(text) === true,
      `delta ${index}`,
    );
    await frames(pane.page, 1);
  }
}

// Scrolls the way touch, momentum, and the scrollbar do: the engine moves, the pane only listens.
function scrollBy(pane: AgentPane, delta: number): Promise<void> {
  return pane.body.evaluate((element, by) => {
    element.scrollTop += by;
  }, delta);
}

// Counts scroll events on the pane, each of which the virtualizer's listener reads one position for.
async function countScrollEvents(pane: AgentPane): Promise<() => Promise<number>> {
  const counter = await pane.body.evaluateHandle((element) => {
    const state = { count: 0 };
    element.addEventListener("scroll", () => state.count++, { passive: true });
    return state;
  });
  return () => counter.evaluate((state) => state.count);
}

// Every read but the one scroll position each scroll event hands the virtualizer is the pane forcing layout.
function expectOnlyPositionReads(sample: RenderSample, scrolls: number, extra: number): void {
  const report = describeSample(sample);
  expect(sample.reads, report).toBeLessThanOrEqual(scrolls + extra);
  if (extra === 0) {
    for (const [site] of sample.sites) expect(site, report).toMatch(/^\S+ scrollTop {2}/);
  }
}

// Streams a reply, then wheels up off the follow zone.
async function readAway(pane: AgentPane): Promise<void> {
  await stream(pane, 30, "live-reply");
  await wheelUp(pane, 400, 300);
}

test("scrolling while reading reads only the scroll position @perf", async ({
  page,
  openPanes,
}) => {
  const pane = await openPane(page, openPanes, "budget-scroll");
  await readAway(pane);
  const scrolls = await countScrollEvents(pane);
  const sample = await measureRender(page, FRAMES, FRAMES * 4, async () => {
    await scrollBy(pane, -30);
    await frames(page, 1);
  });
  const events = await scrolls();
  expectOnlyPositionReads(sample, events, 0);
  const report = describeSample(sample);
  expect(events, `every step must scroll\n${report}`).toBeGreaterThanOrEqual(FRAMES);
  expect(sample.reads, `the probe must still see Weavie's frames\n${report}`).toBeGreaterThan(0);
});

// A run whose one working stage holds the whole history: every row is in its frame, and its head pins on scroll.
const longStage = [
  {
    type: "workflow-run",
    providerId: "acp",
    itemId: "run:r-1",
    run: {
      id: "r-1",
      workflow: "basic-task",
      state: "running",
      startedAtMs: 0,
      endedAtMs: null,
      prompt: "",
      images: [],
    },
  },
  {
    type: "workflow-visit",
    providerId: "acp",
    itemId: "visit:r-1/1",
    visit: {
      run: "r-1",
      id: 1,
      parent: 0,
      stage: "change",
      kind: "work",
      task: 0,
      item: "",
      pass: 1,
      state: "running",
      summary: "",
      reason: "",
      role: null,
      ownConversation: false,
      startedAtMs: 0,
      endedAtMs: null,
      attempts: 0,
    },
  },
  {
    type: "user-message",
    providerId: "acp",
    turnId: "stage",
    itemId: "kickoff",
    text: "do the stage",
    origin: { kind: "workflow", run: "r-1", visit: 1, purpose: "stage" },
  },
  { type: "turn-completed", providerId: "acp", turnId: "stage", status: "completed" },
  ...history,
];

test("scrolling through a long working stage, its head held at the top, reads only the scroll position @perf", async ({
  page,
  openPanes,
}) => {
  await deferredPhase.run(page);
  const pane = await openPanes({ "budget-stage": longStage });
  await expect(page.getByText("Answer 59", { exact: true })).toBeVisible();
  await readAway(pane);
  await expect(page.locator(".agent-rail-pinned .agent-rail-name")).toHaveText("change");
  await expect(pane.body.locator(".agent-row-rail-live").first()).toBeAttached();
  const scrolls = await countScrollEvents(pane);
  const sample = await measureRender(page, FRAMES, FRAMES * 4, async () => {
    await scrollBy(pane, -30);
    await frames(page, 1);
  });
  const events = await scrolls();
  expectOnlyPositionReads(sample, events, 0);
  expect(events, describeSample(sample)).toBeGreaterThanOrEqual(FRAMES);
});

test("scrolling a finding card back into view takes its chart and table sizes from observers @perf", async ({
  page,
  openPanes,
}) => {
  await deferredPhase.run(page);
  const id = "timing";
  const pane = await openPanes({
    findings: [
      ...history,
      {
        providerId: "acp",
        type: "item-completed",
        turnId: "last",
        itemId: "pin",
        itemType: "block",
        category: "finding",
        blockId: id,
      },
    ],
  });
  await expect(page.getByText("Answer 59", { exact: true })).toBeVisible();
  pane.host.publishSession(pane.session.address, "agent", "block", {
    providerId: "acp",
    generation: 1,
    revision: 1,
    block: {
      id,
      title: "Timings",
      finding: {
        chart: {
          kind: "bar",
          x: { type: "category" },
          series: [{ name: "Calls", points: [["read", 12]] }],
        },
        table: {
          replacementCount: 0,
          firstRowId: 0,
          columns: [{ name: "Sample", type: "number" }],
          rows: Array.from({ length: 30 }, (_, n) => [n]),
        },
      },
    },
  });
  const canvas = pane.body.locator(".agent-chart canvas").first();
  await expect(canvas).toBeAttached();
  await scrollBy(pane, -100_000);
  await expect(canvas).toHaveCount(0);
  const sample = await measureRender(page, 1, Infinity, async () => {
    await scrollBy(pane, 100_000);
    await expect(canvas).toBeAttached();
    await expect(pane.body.locator(".agent-table-row").first()).toBeAttached();
    await frames(page, 2);
  });
  const sizeReads = Object.entries(sample.apiReads).filter(([api]) =>
    /^(?:offset|client)(?:Width|Height)$/.test(api),
  );
  expect(sizeReads, describeSample(sample)).toEqual([]);
});

test("output while reading costs a constant per update @perf", async ({ page, openPanes }) => {
  const pane = await openPane(page, openPanes, "budget-reading");
  await readAway(pane);
  const scrolls = await countScrollEvents(pane);
  const sample = await measureRender(page, UPDATES, UPDATES * 8, () =>
    stream(pane, 1, "live-reply"),
  );
  expectOnlyPositionReads(sample, await scrolls(), UPDATES * READS_PER_UPDATE);
});

test("scrolling while output streams costs only the position and the updates @perf", async ({
  page,
  openPanes,
}) => {
  const pane = await openPane(page, openPanes, "budget-scroll-streaming");
  await readAway(pane);
  const scrolls = await countScrollEvents(pane);
  const sample = await measureRender(page, UPDATES, UPDATES * 8, async () => {
    // Toward the live reply, so it stays mounted while still below the follow zone.
    await scrollBy(pane, 5);
    await stream(pane, 1, "live-reply");
  });
  expectOnlyPositionReads(sample, await scrolls(), UPDATES * READS_PER_UPDATE);
});

test("output while following reads no layout @perf", async ({ page, openPanes }) => {
  const pane = await openPane(page, openPanes, "budget-following");
  // Short replies, so none outgrows the viewport and pins at its top.
  await stream(pane, 4, "reply-start");
  expect(await pane.body.evaluate((element) => element.scrollTop)).toBe(0);
  const scrolls = await countScrollEvents(pane);
  let reply = 0;
  const sample = await measureRender(page, UPDATES, UPDATES * 8, () =>
    stream(pane, 1, `reply-${Math.floor(reply++ / 4)}`),
  );
  expectOnlyPositionReads(sample, await scrolls(), 0);
  expect(await pane.body.evaluate((element) => element.scrollTop)).toBe(0);
});

// The smoothed wheel writes the position once a frame, and each notch looks up whether an element under the pointer
// scrolls on its own: a style lookup per element on its path, measured 4.4 per notch, never a layout read.
test("wheeling while reading writes the position and reads no layout @perf", async ({
  page,
  openPanes,
}) => {
  const pane = await openPane(page, openPanes, "budget-wheel");
  await readAway(pane);
  const scrolls = await countScrollEvents(pane);
  const sample = await measureRender(page, FRAMES, FRAMES * 20, async () => {
    await page.mouse.wheel(0, -20);
    await frames(page, 1);
  });
  const report = describeSample(sample);
  const count = (api: string): number =>
    sample.sites.reduce((sum, [site, hits]) => (site.split(" ")[1] === api ? sum + hits : sum), 0);
  expect(count("scrollTop") + count("getComputedStyle"), report).toBe(sample.reads);
  expect(count("scrollTop"), report).toBeLessThanOrEqual(sample.frames + (await scrolls()));
  expect(count("getComputedStyle"), report).toBeLessThanOrEqual(FRAMES * STYLE_LOOKUPS_PER_NOTCH);
});

test("a rolling Sheet sizes incoming timestamps without reformatting retained offscreen rows @perf", async ({
  page,
  openPanes,
}) => {
  const id = "timings";
  const pane = await openPanes({
    timings: [
      {
        providerId: "acp",
        type: "item-completed",
        turnId: "results",
        itemId: id,
        itemType: "block",
        category: "table",
        blockId: id,
      },
    ],
  });
  const columns = Array.from({ length: 24 }, (_, i) => ({ name: `Time ${i}`, type: "time" }));
  const timestamp = (row: number, column: number) =>
    Date.UTC(2000, 0, 1) + (row * columns.length + column) * 60_000;
  const publish = (firstRowId: number) =>
    pane.host.publishSession(pane.session.address, "agent", "block", {
      providerId: "acp",
      generation: 1,
      revision: firstRowId + 1,
      block: {
        id,
        title: "Timings",
        table: {
          replacementCount: 0,
          firstRowId,
          columns,
          rows: Array.from({ length: 2000 }, (_, i) =>
            columns.map((_, c) => timestamp(i + firstRowId, c)),
          ),
        },
      },
    });
  await expect(pane.body.locator(".agent-entry-block")).toBeAttached();
  publish(0);
  await pane.body.getByRole("button", { name: "Sheet", exact: true }).click();
  const first = pane.body.locator(".agent-table-cell").first();
  const before = await first.innerText();
  const calls = await page.evaluateHandle(
    ({ middle, incoming, end }) => {
      const counts = { retainedOffscreen: 0, incoming: 0 };
      const format = Date.prototype.toLocaleString;
      Date.prototype.toLocaleString = function (...args) {
        const time = this.getTime();
        if (time >= middle && time < incoming) counts.retainedOffscreen++;
        if (time >= incoming && time < end) counts.incoming++;
        return format.apply(this, args);
      };
      return counts;
    },
    { middle: timestamp(1000, 0), incoming: timestamp(2000, 0), end: timestamp(2001, 0) },
  );
  publish(1);
  await expect(first).not.toHaveText(before);
  expect(await calls.jsonValue()).toEqual({ retainedOffscreen: 0, incoming: columns.length });
});
