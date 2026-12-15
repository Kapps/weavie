import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import { DatabaseSync } from "node:sqlite";
import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { runCommand, showParked } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";

const revision = (ms: number, change?: string) =>
  JSON.stringify({
    id: "ready",
    title: `Ready in ${ms} ms`,
    detail: change ?? Array.from({ length: 32 }, (_, i) => `Trace sample ${i + 1}.`).join("\n\n"),
    points: [{ head: "Timer stop", text: `The trace ended after ${ms} ms.` }],
    table: { columns: [{ name: "Trace", type: "text" }], rows: [[`capture-${ms}`]] },
    ...(change ? { change } : {}),
  });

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
  await peekPoint.click();
  await peek.getByRole("button", { name: "Open in Activity" }).click();
  const activity = page.getByRole("region", { name: "Finding activity" });
  const event = (title: string) => activity.getByRole("button", { name: new RegExp(title) });
  await expect(event(first)).toHaveAttribute("aria-expanded", "true");
  const activityPoint = activity.getByRole("button", { name: /Timer stop/ });
  await expect(activityPoint).toHaveAttribute("aria-expanded", "true");
  await activityPoint.click();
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
  await surface.getByRole("button", { name: /^Findings\b/ }).click();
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
  await runCommand(page, "Unload Session");
  await showParked(page);
  const parked = page.locator('.session-chip.unloaded[title^="earlier-findings"]');
  await expect(parked).toBeVisible();

  // Earlier journals retained the original title, correction notes and just the newest rich block.
  const journal = new DatabaseSync(join(weavie.home, ".weavie", "acp-conversations.db"));
  try {
    journal.exec("BEGIN");
    const removed = journal
      .prepare(`
      UPDATE pane_events SET message = CASE json_extract(message,'$.ItemType')
        WHEN 'findingUpdate' THEN json_remove(message,'$.FindingRevision','$.Summary')
        ELSE json_remove(message,'$.FindingRevision') END
      WHERE json_extract(message,'$.BlockId') = 'ready' AND json_extract(message,'$.FindingRevision') IS NOT NULL
    `)
      .run();
    expect(removed.changes).toBe(3);
    expect(
      journal.prepare("DELETE FROM finding_revisions WHERE block = 'ready'").run().changes,
    ).toBe(3);
    expect(
      journal
        .prepare(`
        UPDATE blocks SET state = json_remove(state, '$.findingRevision')
        WHERE id = 'ready' AND json_type(state, '$.findingRevision') = 'text'
      `)
        .run().changes,
    ).toBe(1);
    journal.exec("COMMIT");
  } finally {
    journal.close();
  }

  await parked.click();
  await surface.getByRole("button", { name: /^Findings\b/ }).click();
  const activity = page.getByRole("region", { name: "Finding activity" });
  const events = activity.getByRole("article");
  await expect(events).toHaveCount(3);
  await events
    .first()
    .getByRole("button", { name: /Ready in 24 ms/ })
    .click();
  await expect(activity.locator(".agent-table-cell")).toHaveText("capture-24");
  for (const [index, retained] of [
    [1, "Included setup."],
    [2, "Ready in 12 ms"],
  ] as const) {
    const event = events.nth(index);
    await event.getByRole("button").first().click();
    await expect(event).toContainText(retained);
    await expect(event.getByRole("status")).toHaveText(
      "Evidence was not recorded for this revision.",
    );
    await expect(event.locator(".agent-table-cell")).toHaveCount(0);
  }

  await events.first().getByRole("button").first().click();
  await expect(activity.locator(".agent-table-cell")).toHaveText("capture-24");
  await submitAcpDraft(surface, `block:claude:pinFinding:${revision(30, "Included export.")}`);
  await expect(activity.getByRole("button", { name: /Ready in 30 ms/ })).toBeAttached();
  await expect(activity.locator(".agent-table-cell")).toHaveText("capture-24");
  await activity.getByRole("button", { name: "Read correction" }).click();
  await expect(activity.locator(".agent-table-cell")).toHaveText("capture-30");
});
