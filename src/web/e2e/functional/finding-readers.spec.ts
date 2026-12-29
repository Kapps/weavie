import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import { DatabaseSync } from "node:sqlite";
import type { Locator, Page } from "@playwright/test";
import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { openCommandPalette, promptCommand, runCommand, showParked } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";

import { type HeadlessHost, restartAndReconnect } from "../harness/weavie-host";
import { workflowTool } from "../harness/workflows";

const revision = (ms: number, change?: string) =>
  JSON.stringify({
    id: "ready",
    title: `Ready in ${ms} ms`,
    detail: change ?? Array.from({ length: 32 }, (_, i) => `Trace sample ${i + 1}.`).join("\n\n"),
    points: [{ head: "Timer stop", text: `The trace ended after **${ms} ms**.` }],
    table: { columns: [{ name: "Trace", type: "text" }], rows: [[`capture-${ms}`]] },
    ...(change ? { change } : {}),
  });

const agentPaneRight = {
  root: {
    type: "split",
    dir: "row",
    weights: [0.55, 0.45],
    children: [
      { type: "pane", id: "p_editor", kind: "editor" },
      { type: "pane", id: "p_claude", kind: "terminal:claude" },
    ],
  },
};

test("Quick peek and Finding activity keep their reading place through corrections and restore each revision", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "finding-readers");
  const worktree = sessionWorktrees(weavie.workspace)[0]!;
  const first = "Ready in 12 ms";
  const middle = "Ready in 18 ms";
  const last = "Ready in 24 ms";
  const run = surface.getByRole("button", { name: "Run", exact: true });
  await submitAcpDraft(surface, `block:claude:pinFinding:${revision(12)}`);
  await expect(surface.locator(".agent-finding-title")).toHaveText(first);
  await expect(run).toBeVisible();
  await submitAcpDraft(surface, "See `ready` for the trace.");
  const cite = surface.locator(".agent-entry-result .agent-finding-ref", { hasText: "ready" });
  await cite.click();
  const peek = page.getByRole("dialog", { name: "Quick peek" });
  const peekPoint = peek.getByRole("button", { name: /Timer stop/ });
  await expect(peekPoint).toHaveAttribute("aria-expanded", "false");
  await expect(peek.locator(".agent-finding-point-preview strong")).toHaveText("12 ms");
  await expect(peek.getByRole("region", { name: "Finding evidence" })).toBeFocused();
  await page.keyboard.press("PageDown");
  await expect
    .poll(() => peek.locator(".finding-reader-body").evaluate((node) => node.scrollTop))
    .toBeGreaterThan(0);
  const filterToggle = peek.getByRole("button", { name: "Filter Trace" });
  await filterToggle.click();
  const filter = peek.getByRole("dialog", { name: "Filter Trace" });
  const option = filter.getByRole("button", { name: /capture-12/ });
  await option.click();
  await expect(option).toHaveAttribute("aria-pressed", "true");
  await page.keyboard.press("Escape");
  await expect(filter).toBeHidden();
  await expect(filterToggle).toBeFocused();
  await peekPoint.click();
  await peek.getByRole("button", { name: "Open in Activity" }).click();
  const activity = page.getByRole("region", { name: "Finding activity" });
  const event = (title: string) => activity.getByRole("button", { name: new RegExp(title) });
  await expect(event(first)).toHaveAttribute("aria-expanded", "true");
  const activityPoint = activity.getByRole("button", { name: /Timer stop/ });
  await expect(activityPoint).toHaveAttribute("aria-expanded", "true");
  await activityPoint.click();
  await expect(activity.locator(".agent-finding-point-preview strong")).toHaveText("12 ms");
  await cite.click();
  await expect(peekPoint).toHaveAttribute("aria-expanded", "true");
  await page.keyboard.press("Escape");
  await expect(activityPoint).toHaveAttribute("aria-expanded", "false");
  const sample = activity.getByText("Trace sample 24.", { exact: true });
  await sample.scrollIntoViewIfNeeded();
  await expect(sample).toBeInViewport();
  const sampleTop = () => sample.evaluate((node) => node.getBoundingClientRect().top);
  const readingAt = await sampleTop();

  // The adapter reports its parallel results in reverse order and holds the second result until released.
  await writeFile(join(worktree, "hold-block"), "");
  await writeFile(
    join(worktree, "next-instruction"),
    `block-parallel:codex:pinFinding:${revision(24, "Included signing.")}\n${revision(18, "Included setup.")}`,
  );
  await submitAcpDraft(surface, "Check the measurements again.");
  await expect(event(middle)).toBeAttached();
  await cite.click();
  await expect(peek.getByText(middle, { exact: true })).toBeVisible();
  await expect(peek.locator(".agent-table-cell")).toContainText("capture-18");
  await writeFile(join(worktree, "release-block"), "");
  const readCorrection = peek.getByRole("button", { name: "Read correction" });
  await expect(readCorrection).toBeVisible();
  await expect(peek.getByText(middle, { exact: true })).toBeVisible();
  await expect(event(first)).toHaveAttribute("aria-expanded", "true");
  await expect.poll(sampleTop).toBeCloseTo(readingAt, 0);
  await readCorrection.click();
  await expect(peek.getByRole("region", { name: "Finding evidence" })).toBeFocused();
  await expect(peek.getByText(last, { exact: true })).toBeVisible();
  await expect(peek.locator(".agent-table-cell")).toContainText("capture-24");

  await peek.getByRole("button", { name: "Open in Activity" }).click();
  await expect(event(last)).toHaveAttribute("aria-expanded", "true");
  const comparison = activity
    .getByRole("article")
    .filter({ has: page.getByRole("button", { name: new RegExp(last) }) });
  await expect(comparison.getByText(middle, { exact: true })).toBeVisible();
  await expect(comparison).toContainText("Included signing.");
  const search = activity.getByRole("searchbox", { name: "Find a finding" });
  await search.fill("Included setup.");
  await expect(activity.getByRole("article")).toHaveCount(1);
  await expect(event(middle)).toBeVisible();
  await event(middle).click();
  await expect(activity.getByText("Historical revision")).toBeVisible();
  await search.fill("no such finding");
  await expect(activity.getByText("No matching findings")).toBeVisible();
  await search.fill("");
  const readHistory = async () => {
    for (const [title, trace] of [
      [last, "capture-24"],
      [middle, "capture-18"],
      [first, "capture-12"],
    ] as const) {
      await event(title).click();
      await expect(activity.locator(".agent-table-cell")).toHaveText(trace);
    }
  };
  await readHistory();
  await page.reload();
  await expect(event(last)).toHaveAttribute("aria-expanded", "true");
  await expect(event(last)).not.toBeFocused();
  await expect(activity.locator(".agent-table-cell")).toHaveText("capture-24");
  await expect(activityPoint).toHaveAttribute("aria-expanded", "true");
  const titles = activity.locator("[data-revision] .ui-row-name");
  await expect(titles).toHaveCount(3);
  const left = await titles.evaluateAll((nodes) =>
    nodes.map((node) => node.getBoundingClientRect().left),
  );
  expect(new Set(left).size).toBe(1);
  await readHistory();

  await submitAcpDraft(
    surface,
    'block:claude:pinFinding:{"id":"disk","title":"The index is cached."}',
  );
  const newPin = activity.getByRole("button", { name: "Read new pin" });
  await expect(newPin).toBeVisible();
  await expect(event(first)).toHaveAttribute("aria-expanded", "true");
  await newPin.click();
  await expect(event("The index is cached.")).toHaveAttribute("aria-expanded", "true");
});

for (const filtered of [false, true]) {
  test(`a wrapping historical label preserves the paragraph being read in ${filtered ? "filtered" : "unfiltered"} Activity`, async ({
    page,
  }) => {
    await page.setViewportSize({ width: 1040, height: 844 });
    const surface = await createAcpSession(page, "wrapping-revision");
    const id = "startup-measurement-with-setup-and-warmup-in-the-first-exchange";
    const detail = Array.from({ length: 60 }, (_, i) => `Trace paragraph ${i}.`).join("\n\n");
    await submitAcpDraft(
      surface,
      `block:claude:pinFinding:${JSON.stringify({ id, title: "Initial measurement before the startup trace included setup", detail })}`,
    );
    await surface.getByRole("button", { name: /^Findings\b/ }).click();
    const activity = page.getByRole("region", { name: "Finding activity" });
    if (filtered) await activity.getByRole("searchbox").fill("Initial measurement");
    const card = activity
      .getByRole("article")
      .filter({ has: page.getByRole("button", { name: /Initial measurement/ }) });
    const paragraph = card.getByText("Trace paragraph 32.", { exact: true });
    await paragraph.scrollIntoViewIfNeeded();
    const top = () => paragraph.evaluate((el) => el.getBoundingClientRect().top);
    const before = await top();
    await submitAcpDraft(
      surface,
      `block:claude:pinFinding:${JSON.stringify({ id, title: "Revised measurement", change: "Included setup." })}`,
    );
    const marker = card.getByText("Historical revision");
    await expect(marker).toBeVisible();
    await expect(activity.getByRole("article")).toHaveCount(filtered ? 1 : 2);
    const wrapped = await marker.evaluate((el) => {
      const meta = el.parentElement!;
      return (
        meta.getBoundingClientRect().height > parseFloat(getComputedStyle(meta).lineHeight) * 2
      );
    });
    expect(wrapped).toBe(true);
    await expect.poll(top).toBeCloseTo(before, 0);
  });
}

test("restored findings without snapshots show only the evidence their journal retained", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "earlier-findings");
  for (const [ms, change] of [[12], [18, "Included setup."], [24, "Included signing."]] as const) {
    await submitAcpDraft(surface, `block:claude:pinFinding:${revision(ms, change)}`);
    await expect(surface.locator(".agent-finding-title").first()).toHaveText(`Ready in ${ms} ms`);
    await expect(surface.getByRole("button", { name: "Run", exact: true })).toBeVisible();
  }
  for (const pin of [
    { id: "rewound", title: "Original headline", detail: "Original evidence." },
    { id: "partial", title: "First pin", detail: "First body" },
    { id: "partial", title: "Second pin", detail: "Second body", change: "More detail." },
    { id: "partial", title: "Third pin", detail: "Third body", change: "New samples." },
    {
      id: "rewound",
      title: "Discarded headline",
      detail: "Discarded evidence.",
      change: "Replaced the evidence.",
    },
  ]) {
    await submitAcpDraft(surface, `block:claude:pinFinding:${JSON.stringify(pin)}`);
    await expect(surface.locator(".agent-finding-title").last()).toHaveText(pin.title);
    await expect(surface.getByRole("button", { name: "Run", exact: true })).toBeVisible();
  }
  await runCommand(page, "Unload Session");
  await showParked(page);
  const parked = page.locator('.session-chip.unloaded[title^="earlier-findings"]');
  await expect(parked).toBeVisible();

  // Earlier journals retained the original title, correction notes and just the newest rich block.
  const database = join(weavie.home, ".weavie", "acp-conversations.db");
  const journal = new DatabaseSync(database);
  try {
    journal.exec("BEGIN");
    const removed = journal
      .prepare(`
      UPDATE pane_events SET message = CASE json_extract(message,'$.ItemType')
        WHEN 'findingUpdate' THEN json_remove(message,'$.FindingRevision','$.Summary','$.CompletedAtMs')
        ELSE json_remove(message,'$.FindingRevision') END
      WHERE json_extract(message,'$.BlockId') IN ('ready','rewound','partial') AND json_extract(message,'$.FindingRevision') IS NOT NULL
    `)
      .run();
    expect(removed.changes).toBe(8);
    expect(
      journal
        .prepare("DELETE FROM finding_revisions WHERE block IN ('ready','rewound','partial')")
        .run().changes,
    ).toBe(8);
    expect(
      journal
        .prepare(`
        UPDATE blocks SET state = json_remove(state, '$.findingRevision')
        WHERE id IN ('ready','rewound','partial') AND json_type(state, '$.findingRevision') = 'text'
      `)
        .run().changes,
    ).toBe(3);
    // A legacy rewind cut both final corrections but kept their rich blocks.
    const cuts = journal
      .prepare(`
      SELECT json_extract(message,'$.TurnId') AS turn FROM pane_events
      WHERE json_extract(message,'$.BlockId') IN ('rewound','partial') AND json_extract(message,'$.ItemType') = 'findingUpdate'
      ORDER BY sequence DESC LIMIT 2
    `)
      .all();
    expect(cuts).toHaveLength(2);
    for (const { turn } of cuts)
      expect(
        journal
          .prepare("DELETE FROM pane_events WHERE json_extract(message,'$.TurnId') = ?")
          .run(turn!).changes,
      ).toBeGreaterThan(0);
    journal.exec("PRAGMA user_version = 1; COMMIT");
  } finally {
    journal.close();
  }

  await restartAndReconnect(page, weavie as HeadlessHost);
  await showParked(page);
  await parked.click();
  const missing = "Evidence was not recorded for this revision.";
  await expect(
    surface
      .locator("[data-agent-finding-card]")
      .filter({ hasText: "More detail." })
      .getByRole("status"),
  ).toHaveText(missing);
  const migrated = new DatabaseSync(database, { readOnly: true });
  try {
    const retained = migrated
      .prepare(`
      SELECT json_extract(message,'$.Text') AS note, json_extract(message,'$.Summary') AS title,
        json_extract(message,'$.FindingRevision') AS revision, json_extract(message,'$.StartedAtMs') AS started
      FROM pane_events WHERE json_extract(message,'$.BlockId') = 'partial' AND json_extract(message,'$.ItemType') = 'findingUpdate'
    `)
      .all();
    expect(retained).toEqual([
      { note: "More detail.", title: null, revision: null, started: expect.any(Number) },
    ]);
  } finally {
    migrated.close();
  }
  await submitAcpDraft(surface, "See `partial` for the result.");
  await surface.locator(".agent-entry-result .agent-finding-ref", { hasText: "partial" }).click();
  const peek = page.getByRole("dialog", { name: "Quick peek" });
  await expect(peek).toContainText("More detail.");
  await expect(peek.getByRole("status")).toHaveText(missing);
  await expect(peek).not.toContainText("Third pin");
  await expect(peek).not.toContainText("Third body");
  await peek.getByRole("button", { name: "Open in Activity" }).click();
  const activity = page.getByRole("region", { name: "Finding activity" });
  const correction = activity.getByRole("article").filter({ hasText: "Corrected · partial" });
  await expect(correction.getByRole("button").first()).toHaveAttribute("aria-expanded", "true");
  await expect(correction).toContainText("More detail.");
  await expect(correction.getByRole("status")).toHaveText(missing);
  await expect(correction).not.toContainText("Third pin");
  await expect(correction).not.toContainText("Third body");
  const saved = activity.getByRole("article").filter({ hasText: "Third pin" });
  await saved.getByRole("button", { name: /Saved evidence · revision unknown/ }).click();
  await expect(saved).toContainText("Third body");
  await expect(saved).not.toContainText("More detail.");
  await expect(saved.locator("time")).toHaveCount(0);
  await expect(surface.getByText("Third pin", { exact: true })).toHaveCount(0);
  await activity.getByRole("button", { name: /Original headline/ }).click();
  await expect(activity.getByRole("status")).toHaveText(missing);
  await expect(activity.getByText("Discarded evidence.")).toHaveCount(0);
  const ready = activity
    .getByRole("article")
    .filter({ has: page.getByRole("button", { name: /\bready\b/i }) });
  const events = ready.filter({ hasNotText: "Saved evidence" });
  const samples = ready.getByRole("button", {
    name: /Saved evidence · revision unknown.*Ready in 24 ms/,
  });
  await expect(events).toHaveCount(3);
  await samples.click();
  await expect(activity.locator(".agent-table-cell")).toHaveText("capture-24");
  for (const [index, retained] of [
    [0, "Included signing."],
    [1, "Included setup."],
    [2, "Ready in 12 ms"],
  ] as const) {
    const event = events.nth(index);
    await event.getByRole("button").first().click();
    await expect(event).toContainText(retained);
    if (index > 0) await expect(event.getByText("Historical revision")).toBeVisible();
    if (index < 2) await expect(event.locator("time")).toHaveCount(0);
    await expect(event.getByRole("status")).toHaveText(missing);
    await expect(event.locator(".agent-table-cell")).toHaveCount(0);
  }

  await samples.click();
  await expect(activity.locator(".agent-table-cell")).toHaveText("capture-24");
  await submitAcpDraft(
    surface,
    `block-refused:first:pinFinding:${revision(27, "Refused correction.")}`,
  );
  // The host commits the retraction before completing this turn. Wait for its prompt and then the idle composer.
  await expect(
    surface.locator(".agent-tone-user").filter({ hasText: "block-refused:first:pinFinding:" }),
  ).toBeVisible();
  await expect(surface.getByRole("button", { name: "Run", exact: true })).toBeVisible();
  const restored = new DatabaseSync(database, { readOnly: true });
  try {
    const retraction = restored.prepare(`
      SELECT count(*) AS count FROM pane_events WHERE json_extract(message,'$.Type') = 'item-retracted'
        AND json_extract(message,'$.BlockId') = 'ready' AND json_extract(message,'$.ItemType') = 'findingUpdate'
    `);
    expect(retraction.get()?.count).toBe(1);
  } finally {
    restored.close();
  }
  await expect(events).toHaveCount(3);
  await page.reload();
  await surface.getByRole("button", { name: /^Findings\b/ }).click();
  await samples.click();
  await expect(activity.locator(".agent-table-cell")).toHaveText("capture-24");
  await submitAcpDraft(surface, `block:claude:pinFinding:${revision(30, "Included export.")}`);
  await expect(activity.getByRole("button", { name: /Ready in 30 ms/ })).toBeAttached();
  await expect(activity.locator(".agent-table-cell")).toHaveText("capture-24");
  await expect(samples).toHaveAttribute("aria-expanded", "true");
  await activity.getByRole("button", { name: "Read correction" }).click();
  await expect(activity.locator(".agent-table-cell")).toHaveText("capture-30");
});

test("a filtered reading position survives a session switch and an explicit citation opens outside that filter", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "finding-search");
  const detail = Array.from({ length: 70 }, (_, i) => `Recorded sample ${i}.`).join("\n\n");
  for (const id of ["older", "newer"]) {
    await submitAcpDraft(
      surface,
      `block:claude:pinFinding:${JSON.stringify({ id, title: `${id} headline`, detail })}`,
    );
    await expect(surface.locator(".agent-finding-title").last()).toHaveText(`${id} headline`);
  }
  await submitAcpDraft(surface, "Read `newer` here.");
  const citation = surface.locator(".agent-entry-result .agent-finding-ref").last();
  await surface.getByRole("button", { name: /^Findings\b/ }).click();
  const activity = page.getByRole("region", { name: "Finding activity" });
  const search = activity.getByRole("searchbox");
  await search.fill("older");
  await activity.getByRole("button", { name: /older headline/ }).click();
  const sample = activity.getByText("Recorded sample 44.", { exact: true });
  await sample.scrollIntoViewIfNeeded();
  const offset = () => sample.evaluate((node) => node.getBoundingClientRect().top);
  const top = await offset();
  await createAcpSession(page, "other-reader");
  await page.locator('.session-chip[title^="finding-search —"]').click();
  await expect(search).toHaveValue("older");
  await expect.poll(offset).toBeCloseTo(top, 0);
  await expect(activity.getByRole("button", { name: /older headline/ })).not.toBeFocused();
  await citation.click();
  await page.getByRole("button", { name: "Open in Activity" }).click();
  const heading = activity.getByRole("button", { name: /newer headline/ });
  await expect(search).toHaveValue("");
  await expect(heading).toBeFocused();
  await expect(heading).toBeInViewport({ ratio: 1 });
});

const longId = "how_far_away_an_enemy_wakes_when_the_camera_is_zoomed_out";

async function citeAtLength(page: Page, session: string, reply: string) {
  await page.setViewportSize({ width: 1800, height: 900 });
  const surface = await createAcpSession(page, session);
  await submitAcpDraft(
    surface,
    `block:claude:pinFinding:${JSON.stringify({ id: longId, title: "Enemies wake at 48 m.", detail: "Measured." })}`,
  );
  await expect(surface.locator(".agent-finding-title")).toBeVisible();
  await submitAcpDraft(surface, reply);
  const cite = surface.locator(".agent-entry-result .agent-finding-ref");
  await expect(cite).toBeVisible();
  const edges = async (element: Locator) => {
    const { x, y, width, height } = (await element.boundingBox())!;
    return { left: Math.round(x), right: Math.round(x + width), y, height };
  };
  const clickAt = async (x: number) => {
    const { y, height } = await edges(cite);
    await page.mouse.click(x, y + height / 2);
  };
  const peek = page.getByRole("dialog", { name: "Quick peek" });
  return { surface, cite, peek, edges, clickAt };
}

test("Quick peek opens at the click on a long citation and beside the whole citation from a key", async ({
  page,
}) => {
  const { surface, cite, peek, edges, clickAt } = await citeAtLength(
    page,
    "long-citation",
    `See \`${longId}\`.`,
  );
  const link = await edges(cite);
  expect(link.right - link.left).toBeGreaterThan(400);

  // The second click lands while the first peek is open, and moves it.
  for (const x of [link.right - 12, link.left + 12]) {
    await clickAt(x);
    await expect.poll(async () => (await edges(peek)).left).toBe(x + 6);
    // Level with the citation, or as near as its height allows inside the window.
    const { y, height } = await edges(peek);
    expect(y).toBeCloseTo(Math.min(link.y, 900 - 8 - height), 1);
  }
  await page.keyboard.press("Escape");
  await expect(cite).toBeFocused();
  await cite.press("Enter");
  await expect.poll(async () => (await edges(peek)).left).toBe(link.right + 6);

  await page.keyboard.press("Escape");
  await workflowTool(surface, "setLayout", agentPaneRight);
  await expect.poll(async () => (await edges(cite)).left).toBeGreaterThan(900);
  const far = (await edges(cite)).right - 12;
  await clickAt(far);
  await expect.poll(async () => (await edges(peek)).right).toBe(far - 6);
});

test("Quick peek holds still as the wheel scrolls its table, and follows the citation as the window resizes", async ({
  page,
}) => {
  const { surface, cite, peek, edges, clickAt } = await citeAtLength(
    page,
    "scrolled-citation",
    `Distances:\n\n| Evidence | Trace |\n| --- | --- |\n| \`${longId}\` | \`${"capture_".repeat(9)}\` |`,
  );
  const table = surface.locator(".agent-entry-result table");
  const scrolled = () => table.evaluate((element) => element.scrollLeft);
  const click = (await edges(cite)).left + 12;
  await clickAt(click);
  await expect.poll(async () => (await edges(peek)).left).toBe(click + 6);
  const opened = await edges(peek);

  // The mouse stays where it clicked, so a peek that followed the citation would come under it and take the wheel.
  for (let left = 100; left <= 600; left += 100) {
    await page.mouse.wheel(100, 0);
    await expect.poll(scrolled).toBe(left);
  }
  expect((await edges(cite)).right).toBeLessThan((await edges(table)).left);
  expect(await edges(peek)).toEqual(opened);
  await page.keyboard.press("Escape");
  await expect(cite).toBeFocused();

  // With more room the browser scrolls the table back, which moves the citation without the wheel.
  await page.mouse.wheel(-100, 0);
  await expect.poll(scrolled).toBe(500);
  const along = 540;
  await clickAt((await edges(cite)).left + along);
  await expect(peek).toBeVisible();
  await page.setViewportSize({ width: 3600, height: 900 });
  await expect.poll(scrolled).toBeLessThan(300);
  await expect
    .poll(async () => (await edges(peek)).left - (await edges(cite)).left)
    .toBe(along + 6);

  // From a key the peek is beside what the table shows of a citation wider than it.
  await page.keyboard.press("Escape");
  await page.setViewportSize({ width: 1000, height: 900 });
  await cite.press("Enter");
  const shown = await edges(table);
  expect((await edges(cite)).right).toBeGreaterThan(shown.right);
  await expect.poll(async () => (await edges(peek)).left).toBe(shown.right + 6);
});

test("Quick peek opens at a reading width and keeps the width its edge is dragged to", async ({
  page,
}) => {
  await page.setViewportSize({ width: 1800, height: 900 });
  const surface = await createAcpSession(page, "wide-peek");
  await submitAcpDraft(surface, `block:claude:pinFinding:${revision(12)}`);
  await expect(surface.locator(".agent-finding-title")).toBeVisible();
  await submitAcpDraft(surface, "See `ready` for the trace.");
  const cite = surface.locator(".agent-entry-result .agent-finding-ref", { hasText: "ready" });
  const peek = page.getByRole("dialog", { name: "Quick peek" });
  const handle = peek.getByRole("button", { name: "Resize Quick Peek" });
  const box = async (element: typeof peek) => (await element.boundingBox())!;
  const width = async () => Math.round((await box(peek)).width);
  await cite.click();
  await expect(peek).toBeVisible();
  const reading = await peek
    .locator(".finding-reader-body")
    .evaluate((el) => Math.round(48 * Number.parseFloat(getComputedStyle(el).fontSize)));
  await expect.poll(width).toBe(reading);

  const drag = async (dx: number) => {
    const grip = await box(handle);
    await page.mouse.move(grip.x + grip.width / 2, grip.y + grip.height / 2);
    await page.mouse.down();
    await page.mouse.move(grip.x + grip.width / 2 + dx, grip.y + grip.height / 2, { steps: 4 });
    await page.mouse.up();
  };
  const left = (await box(peek)).x;
  await drag(-200);
  await expect.poll(width).toBe(reading - 200);
  expect((await box(peek)).x).toBe(left);
  // Escape in the palette closes only the palette.
  await openCommandPalette(page);
  await page.keyboard.press("Escape");
  await expect(page.locator(".tb-omnibar-box")).not.toHaveClass(/\bopen\b/);
  await expect(peek).toBeVisible();
  await runCommand(page, "Resize Quick Peek");
  await expect(handle).toBeFocused();
  await page.keyboard.press("ArrowRight");
  await expect.poll(width).toBe(reading - 160);

  await page.keyboard.press("Escape");
  await expect(peek).toBeHidden();
  await page.reload();
  await expect(page.locator("#splash")).toHaveCount(0);
  await cite.click();
  await expect.poll(width).toBe(reading - 160);

  // With more room left of the citation the peek sits left of it and its drag edge is its left one.
  await page.keyboard.press("Escape");
  await workflowTool(surface, "setLayout", agentPaneRight);
  await cite.press("Enter");
  const right = async () => Math.round((await box(peek)).x + (await box(peek)).width);
  const start = Math.round((await box(cite)).x - 6);
  await expect.poll(right).toBe(start);
  await drag(60);
  await expect.poll(width).toBe(reading - 220);
  expect(await right()).toBe(start);
  await handle.focus();
  await page.keyboard.press("ArrowLeft");
  await expect.poll(width).toBe(reading - 180);
  expect(await right()).toBe(start);
  await drag(-(await box(handle)).x);
  await expect.poll(async () => Math.round((await box(peek)).x)).toBe(8);

  // With less room than its width the peek is as wide as the room. That room is fractional, yet a key press from
  // it is kept.
  await page.keyboard.press("Escape");
  await page.setViewportSize({ width: 1000, height: 900 });
  await surface.locator(".pane-fullscreen").click();
  await cite.press("Enter");
  const citation = await box(cite);
  await expect
    .poll(async () => Math.round((await box(peek)).x))
    .toBe(Math.round(citation.x + citation.width + 6));
  const room = 1000 - 8 - (citation.x + citation.width + 6);
  await expect.poll(async () => (await box(peek)).width).toBeCloseTo(room, 2);
  expect(room % 1).not.toBe(0);
  await handle.focus();
  await page.keyboard.press("ArrowLeft");
  await expect.poll(width).toBe(Math.round(room - 40));
  await page.keyboard.press("Escape");
  await page.reload();
  await expect(page.locator("#splash")).toHaveCount(0);
  await surface.locator(".pane-fullscreen").click();
  await cite.click();
  await expect.poll(width).toBe(Math.round(room - 40));
});

test("a narrow Quick peek keeps both ends of the conversation readable and ignores body scrolling", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "narrow-peek");
  await workflowTool(surface, "setSetting", { key: "agent.findings.previewLines", value: 0 });
  await submitAcpDraft(surface, `block:claude:pinFinding:${revision(12)}`);
  await expect(surface.locator(".agent-finding-title")).toBeVisible();
  await submitAcpDraft(
    surface,
    ["filler ".repeat(600), "See `ready`.", "filler ".repeat(600)].join("\n\n"),
  );
  const citation = surface.locator(".agent-entry-result .agent-finding-ref");
  await expect(citation).toBeAttached();
  await expect(surface.getByRole("button", { name: "Run", exact: true })).toBeVisible();
  await page.setViewportSize({ width: 390, height: 844 });
  await page
    .locator(".mobile-surface-bar")
    .getByRole("button", { name: "Agent", exact: true })
    .click();
  const peek = page.getByRole("dialog", { name: "Quick peek" });
  await citation.click();
  await expect(peek).toBeVisible();
  await expect(peek.getByRole("button", { name: "Timer stop" })).toBeVisible();
  // Above or below the citation there is no drag edge, and the palette offers no command for one.
  await expect(peek.getByRole("button", { name: "Resize Quick Peek" })).toBeHidden();
  await promptCommand(page, "Resize Quick Peek");
  await expect(page.locator(".tb-omnibar-row", { hasText: "Resize Quick Peek" })).toHaveCount(0);
  await page.keyboard.press("Escape");
  await expect(peek).toBeVisible();
  await expect(peek.locator(".agent-finding-point-preview")).toHaveCount(0);
  for (const edge of ["start", "end"] as const) {
    await citation.evaluate((el, block) => el.scrollIntoView({ block }), edge);
    const gap = () =>
      peek.evaluate((panel, side) => {
        const anchor = document
          .querySelector('.agent-finding-ref[aria-expanded="true"]')!
          .getBoundingClientRect();
        const bounds = panel.getBoundingClientRect();
        return side === "start" ? bounds.top - anchor.bottom : anchor.top - bounds.bottom;
      }, edge);
    await expect.poll(gap).toBeGreaterThan(0);
    await expect(peek).toBeInViewport({ ratio: 1 });
    const reads = await peek.evaluate(async (panel) => {
      const anchor = document.querySelector('.agent-finding-ref[aria-expanded="true"]')!;
      let count = 0;
      const refs = [panel, anchor].map((node) => {
        const original = node.getBoundingClientRect;
        node.getBoundingClientRect = () => {
          count++;
          return original.call(node);
        };
        return () => {
          node.getBoundingClientRect = original;
        };
      });
      const body = panel.querySelector(".finding-reader-body")!;
      for (let n = 0; n < 4; n++) {
        body.scrollTop += 25;
        await new Promise(requestAnimationFrame);
      }
      for (const restore of refs) restore();
      return count;
    });
    expect(reads).toBe(0);
  }
  await page.keyboard.press("Escape");
  await expect(citation).toBeFocused();
});
