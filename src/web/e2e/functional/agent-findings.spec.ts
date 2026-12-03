import { existsSync } from "node:fs";
import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Locator } from "@playwright/test";
import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { expectRevealed, runCommand } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";

const pin = (title: string, detail?: string, change?: string): string =>
  `block:claude:pinFinding:${JSON.stringify({ id: "cause", title, ...(detail ? { detail } : {}), ...(change ? { change } : {}) })}`;

test("a pinned finding is a card where it was pinned, opens to its detail, and opens inline where it is updated", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "agent-findings");
  const card = surface.locator(".agent-finding:not(.agent-finding-updated)");
  const updated = surface.locator(".agent-finding-updated");
  const mark = card.locator(".agent-finding-updated-mark");

  await submitAcpDraft(
    surface,
    pin("The review opens with no merge check.", "`ReadOperationAsync` has **one** caller."),
  );
  await expect(card.locator(".agent-finding-id")).toHaveText("cause");
  await expect(mark).toHaveCount(0);

  await expect(card.locator(".agent-finding-title")).toHaveText(
    "The review opens with no merge check.",
  );
  // The pin is never drawn as a tool call.
  await expect(
    surface.locator(".agent-entry:not(.agent-tone-user)").getByText("pinFinding"),
  ).toHaveCount(0);
  await expect(card.locator(".agent-finding-detail")).toHaveCount(0);
  await card.getByRole("button", { expanded: false }).click();
  await expect(card.locator(".agent-finding-detail strong")).toHaveText("one");

  await submitAcpDraft(surface, "filler ".repeat(900));
  await expect(surface.locator(".agent-markdown", { hasText: "echo: filler" })).toBeVisible();
  await expect(card).not.toBeInViewport();

  await submitAcpDraft(
    surface,
    pin(
      "The review checks for a merge, but too late.",
      undefined,
      "It does check, after the read.",
    ),
  );

  await expect(card).toHaveCount(1);
  await expect(mark).toHaveText("Updated");
  await expect(updated.locator(".agent-finding-id")).toHaveText("cause");
  await expect(updated.locator(".agent-finding-title")).toHaveText(
    "It does check, after the read.",
  );
  await updated.getByRole("button", { expanded: false }).click();
  await expect(updated.locator(".agent-finding-detail")).toHaveText(
    "The review checks for a merge, but too late.",
  );
  await expect(updated).toBeInViewport();
  await expect(card).not.toBeInViewport();
  await updated.getByRole("button", { expanded: true }).press("Enter");
  await expect(updated.locator(".agent-finding-detail")).toBeHidden();
  // The replacement carries no detail, so the card has nothing to open.
  await expect(card.locator(".agent-card-plus")).toHaveCount(0);
  await expect(card).not.toHaveAttribute("data-open");

  await page.reload();
  await expect(card.locator(".agent-finding-title")).toHaveText(
    "The review checks for a merge, but too late.",
  );
  await expect(updated).toHaveCount(1);
  // The mark lasts until the user speaks again.
  await expect(mark).toHaveCount(1);
  await submitAcpDraft(surface, "and now?");
  await expect(mark).toHaveCount(0);
  await expect(updated).toHaveCount(1);
});

test("each prompt selects its first finding and reading shortcuts keep the draft focused", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "read-findings");
  const draft = surface.locator("[data-agent-composer] textarea");
  const cards = surface.locator(".agent-finding");
  const first = cards.nth(0);
  const second = cards.nth(1);
  const find = (id: string) =>
    JSON.stringify({ id, title: `Finding ${id}`, detail: `Evidence for ${id}` });
  await submitAcpDraft(surface, `block-parallel:claude:pinFinding:${find("one")}\n${find("two")}`);
  await expect(cards).toHaveCount(2);
  await expect(first).toHaveAttribute("aria-current", "true");
  await expect(draft).toBeFocused();
  await draft.fill("unfinished draft");

  const step = (card: Locator, name: string) => card.getByRole("button", { name, exact: true });
  const next = step(first, "Next Finding");
  const prev = step(second, "Previous Finding");
  await expect(next).toHaveAttribute("title", "Next Finding (Alt+Shift+Down)");
  await expect(prev).toHaveAttribute("title", "Previous Finding (Alt+Shift+Up)");
  await expect(step(first, "Previous Finding")).toBeDisabled();
  await expect(step(first, "Previous Finding")).toHaveAttribute("title", "First finding");
  await expect(step(second, "Next Finding")).toBeDisabled();
  await expect(step(second, "Next Finding")).toHaveAttribute("title", "Last finding");
  await first.getByRole("button", { expanded: false }).click();
  await draft.press("Alt+Shift+ArrowDown");
  await expect(second).toHaveAttribute("aria-current", "true");
  await expect(first.getByRole("button", { expanded: false })).toBeVisible();
  await expect(second.getByRole("button", { expanded: true })).toHaveAttribute(
    "title",
    "Toggle Finding Evidence (Alt+Shift+Enter)",
  );
  await draft.press("Alt+Shift+Enter");
  await expect(second.getByRole("button", { expanded: false })).toBeVisible();
  await expect(draft).toBeFocused();
  await expect(draft).toHaveValue("unfinished draft");
  await draft.press("Alt+Shift+Enter");
  await expect(second.getByRole("button", { expanded: true })).toBeVisible();
  await draft.press("Alt+Shift+ArrowUp");
  await expect(first).toHaveAttribute("aria-current", "true");
  await expect(first.getByRole("button", { expanded: true })).toBeVisible();
  await expect(second.getByRole("button", { expanded: false })).toBeVisible();
  // A card's arrows step from that card, whichever finding was selected.
  await prev.click();
  await expect(first).toHaveAttribute("aria-current", "true");
  await expect(second.getByRole("button", { expanded: false })).toBeVisible();
  await next.click();
  await expect(second).toHaveAttribute("aria-current", "true");
  await expect(second.getByRole("button", { expanded: true })).toBeVisible();
  await expect(first.getByRole("button", { expanded: false })).toBeVisible();
  await next.click();
  await expect(second).toHaveAttribute("aria-current", "true");
  await prev.click();
  await expect(first).toHaveAttribute("aria-current", "true");

  await writeFile(
    join(weavie.home, ".weavie", "keybindings.json"),
    JSON.stringify([
      { key: "alt+shift+down", command: "-weavie.agent.nextFinding" },
      { key: "alt+j", command: "weavie.agent.nextFinding" },
    ]),
  );
  await expect(next).toHaveAttribute("title", "Next Finding (Alt+J)");
  await draft.press("Alt+j");
  await expect(second).toHaveAttribute("aria-current", "true");

  const id = await second.locator(".agent-finding-id").innerText();
  await runCommand(page, "Comment on Finding");
  const comment = page.getByRole("dialog", { name: "Comment on Finding" });
  await comment.getByRole("textbox").fill("verify this");
  await comment.getByRole("button", { name: "Send", exact: true }).click();
  await expect(surface.locator(".agent-markdown", { hasText: "echo: verify this" })).toContainText(
    `Finding “Finding ${id}” (${id})`,
  );

  const worktree = sessionWorktrees(weavie.workspace)[0]!;
  await writeFile(join(worktree, "hold-block"), "");
  await submitAcpDraft(surface, pin("A new prompt has a finding with no evidence."));
  await expect(surface.locator(".agent-working")).toBeVisible();
  await draft.fill("typing while the first finding arrives");
  await writeFile(join(worktree, "release-block"), "");
  const newest = cards.filter({ has: page.getByText("cause", { exact: true }) });
  await expect(newest).toHaveAttribute("aria-current", "true");
  await expect(surface.locator('.agent-finding[aria-current="true"]')).toHaveCount(1);
  await expect(newest.locator(".agent-card-plus")).toHaveCount(0);
  await expect(draft).toHaveValue("typing while the first finding arrives");
  await expect(draft).toBeFocused();
  await draft.press("Alt+Shift+ArrowUp");
  const selected = surface.locator('.agent-finding[aria-current="true"]');
  await expect(selected.getByRole("button", { expanded: true })).toBeVisible();
  await draft.press("Alt+j");
  await expect(newest).toHaveAttribute("aria-current", "true");
  await expect(newest).not.toHaveAttribute("data-open");
});

test("a finding takes a comment whole, or on words highlighted in its detail", async ({ page }) => {
  const surface = await createAcpSession(page, "agent-finding-comments");
  const card = surface.locator(".agent-finding");
  // As the echoed prompt's markdown draws the straight quotes around the title.
  const named = "Finding “The review opens with no merge check.” (cause)";
  await submitAcpDraft(
    surface,
    pin("The review opens with no merge check.", "ReadOperationAsync has one caller."),
  );
  const comment = page
    .getByRole("dialog", { name: "Comment on Finding" })
    .getByRole("textbox", { name: "Comment", exact: true });
  const chips = surface.locator("[data-agent-composer] .agent-attachment-selection");

  // A lone finding has nowhere to step.
  await expect(card.getByRole("button", { name: "Next Finding", exact: true })).toHaveCount(0);
  await card.getByRole("button", { name: "Comment on Finding" }).click();
  await expect(comment).toBeFocused();
  await page.keyboard.type("check the merge first");
  await page.keyboard.press("Enter");
  await expect(
    surface.locator(".agent-markdown", { hasText: "echo: check the merge first" }),
  ).toContainText(named);

  // The card last pressed owns the command, so the palette comments on it.
  await card.getByRole("button", { expanded: false }).click();
  await runCommand(page, "Comment on Finding");
  await expect(comment).toBeFocused();
  // Asked again, the comment being written keeps its draft.
  await page.keyboard.type("a draft");
  await page.keyboard.press("ControlOrMeta+Shift+p");
  await page.locator(".tb-omnibar-input").fill(">Comment on Finding");
  await page.locator(".tb-omnibar-row", { hasText: "Comment on Finding" }).click();
  await expect(comment).toBeFocused();
  await expect(comment).toHaveValue("a draft");
  await page.keyboard.press("Escape");

  await expect(page.locator(".agent-working")).toHaveCount(0);
  const detail = (await card.locator(".agent-finding-detail p").boundingBox())!;
  await page.mouse.move(detail.x + 1, detail.y + detail.height / 2);
  await page.mouse.down();
  await page.mouse.move(detail.x + detail.width - 1, detail.y + detail.height / 2, { steps: 8 });
  await page.mouse.up();
  await page.getByRole("button", { name: "Attach Selection to Prompt", exact: true }).click();
  await expect(chips).toContainText("ReadOperationAsync has one caller.");
  await submitAcpDraft(surface, "why only one");
  await expect(surface.locator(".agent-markdown", { hasText: "echo: why only one" })).toContainText(
    `${named}\n\nReadOperationAsync has one caller.`,
  );
});

test("a BTW finding update wraps its title and keeps comments and evidence in its reply", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "btw-finding-comments");
  await submitAcpDraft(surface, `/btw ${pin("The lookup has one caller.")}`);
  const aside = surface.locator("[data-agent-aside]");
  await expect(aside.locator(".agent-finding")).toBeVisible();
  await aside.getByRole("button", { name: "Reply", exact: true }).click();
  const reply = aside.getByRole("textbox", { name: "Reply to BTW" });
  const title = "LookupResult".repeat(10);
  const finding = {
    id: "cause",
    title,
    change: "The lookup result has a longer name.",
    table: { columns: [{ name: "Caller", type: "text" }], rows: [["Lookup"]] },
  };
  await reply.fill(`block:claude:pinFinding:${JSON.stringify(finding)}`);
  await reply.press("Enter");
  const update = aside.locator(".agent-finding-updated");
  await update.getByRole("button", { expanded: false }).click();
  const inlineTitle = update.getByText(title, { exact: true });
  await expect(inlineTitle).toBeVisible();
  expect(await inlineTitle.evaluate((el) => el.scrollWidth <= el.clientWidth)).toBe(true);

  // Scrolled to first: a click's own scroll into view would close the actions it opens.
  const cell = update.locator(".agent-table-cell");
  await cell.scrollIntoViewIfNeeded();
  await cell.click();
  await page.getByRole("button", { name: "Attach Selection to Prompt", exact: true }).click();
  const chips = aside.locator(".agent-attachment-selection");
  await expect(chips).toHaveCount(1);
  await expect(reply).toBeVisible();
  await reply.fill("unfinished side reply");
  const comment = update.getByRole("button", { name: "Comment on Finding" });
  const dialog = page.getByRole("dialog", { name: "Comment on Finding" });
  await comment.click();
  await dialog.getByRole("textbox").fill("keep this question");
  await dialog.getByRole("button", { name: "Add to context" }).click();
  await expect(chips).toHaveCount(2);
  await comment.focus();
  await runCommand(page, "Comment on Finding");
  await dialog.getByRole("textbox").fill("which lookup?");
  await dialog.getByRole("button", { name: "Send", exact: true }).click();
  await expect(aside.locator(".agent-markdown", { hasText: "echo: which lookup?" })).toContainText(
    `Finding “${title}” (cause)`,
  );
  await expect(reply).toHaveValue("unfinished side reply");
  await expect(chips).toHaveCount(2);
  await expect(surface.locator("[data-agent-composer] .agent-attachment-selection")).toHaveCount(0);
});

test("a finding comment steers its running BTW and leaves staged context in that reply", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "btw-finding-steering");
  await submitAcpDraft(surface, `/btw ${pin("Two callers")}`);
  const aside = surface.locator("[data-agent-aside]");
  await expect(aside.locator(".agent-finding-title")).toHaveText("Two callers");
  await aside.getByRole("button", { name: "Reply", exact: true }).click();
  const reply = aside.getByRole("textbox", { name: "Reply to BTW" });
  await reply.fill("hold");
  await reply.press("Enter");
  const held = join(sessionWorktrees(weavie.workspace)[0]!, "hold-started");
  await expect.poll(() => existsSync(held)).toBe(true);

  const comment = aside.getByRole("button", { name: "Comment on Finding" });
  const dialog = page.getByRole("dialog", { name: "Comment on Finding" });
  await comment.click();
  await dialog.getByRole("textbox").fill("Keep for later");
  await dialog.getByRole("button", { name: "Add to context" }).click();
  const chip = aside.locator(".agent-attachment-selection");
  await expect(chip).toContainText("Keep for later");
  await comment.click();
  await dialog.getByRole("textbox").fill("Check both callers");
  await dialog.getByRole("button", { name: "Send", exact: true }).click();
  await expect(
    aside.locator(".agent-markdown", { hasText: "steered: Check both callers" }),
  ).toContainText("Finding “Two callers” (cause)");
  await expect(chip).toContainText("Keep for later");
});

test("a finding's id in a reply says what it found and shows its card, and only the primary conversation's", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "agent-finding-mention");
  const card = surface.locator(".agent-finding");
  await submitAcpDraft(surface, pin("The review opens with no merge check.", "One caller."));
  await expect(card.locator(".agent-finding-title")).toBeVisible();

  // A long reply pushes the card out of view; an authored link in emphasis keeps its destination.
  await submitAcpDraft(
    surface,
    `${"filler ".repeat(900)} see *cause*, *other* and *[cause](https://example.com)*`,
  );
  const mention = surface.locator(".agent-markdown .agent-finding-ref");
  await expect(mention).toHaveText(["cause"]);
  await expect(surface.locator('.agent-markdown a[href="https://example.com"]')).toHaveText(
    "cause",
  );
  await expect(card).not.toBeInViewport();

  await mention.focus();
  await expect(mention).toHaveAttribute("title", "The review opens with no merge check.");
  await page.keyboard.press("Enter");
  await expect(card.locator(".agent-finding-detail")).toHaveText("One caller.");
  await expect(card).toBeInViewport();

  // Shown once: the reader can leave it again.
  await surface.locator(".agent-transcript").hover();
  await page.mouse.wheel(0, 100_000);
  await expect(card).not.toBeInViewport();
  await submitAcpDraft(surface, "next");
  await expect(surface).toContainText("echo: next");
  await expect(card).not.toBeInViewport();

  // A side conversation's reply names no finding of the primary's.
  await submitAcpDraft(surface, "/btw about *cause*");
  const aside = surface.locator("[data-agent-aside]");
  await expect(aside).toContainText("echo: about cause");
  await expect(aside.locator(".agent-finding-ref")).toHaveCount(0);
});

const startup = [
  "export async function start(host: Host): Promise<void> {",
  "  await host.restore();",
  "  host.markReady();",
  "}",
  "",
  "export async function restore(sessions: Session[]): Promise<void> {",
  "  for (const session of sessions) await session.load();",
  "}",
  "",
].join("\n");

const evidence = {
  id: "slow-start",
  title: "The window stays white until the slowest session restores.",
  path: {
    title: "How one session holds the page",
    frames: [
      { path: "startup.ts", line: 2, token: "restore", text: "Start waits for every restore." },
      {
        path: "startup.ts",
        line: 7,
        token: "session.load()",
        text: "Each session loads in turn.",
        flag: "waits here",
      },
    ],
  },
  chart: {
    kind: "bar",
    x: { type: "category" },
    series: [
      {
        name: "restore ms",
        points: [
          ["a", 120],
          ["b", 4800],
        ],
      },
    ],
  },
  table: {
    columns: [
      { name: "session", type: "text" },
      { name: "ms", type: "number" },
    ],
    rows: [
      ["a", 120],
      ["b", 4800],
    ],
  },
};

test("a finding opens to its call path, chart and table, and a frame's file opens at its line", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "finding-evidence");
  await writeFile(join(sessionWorktrees(weavie.workspace)[0]!, "startup.ts"), startup);
  const card = surface.locator(".agent-finding:not(.agent-finding-updated)");
  const frames = card.locator(".agent-call-frame");
  const pin = (finding: object): string => `block:claude:pinFinding:${JSON.stringify(finding)}`;

  // A frame whose line does not hold its token is refused with the real line, and nothing is pinned.
  const wrong = structuredClone(evidence);
  wrong.path.frames[1]!.line = 6;
  await submitAcpDraft(surface, pin(wrong));
  await surface.locator("summary", { hasText: "1 other" }).click();
  await surface.locator("summary", { hasText: "show output" }).click();
  await expect(surface.getByText("'session.load()' is on line 7.")).toBeVisible();
  await expect(card).toHaveCount(0);

  await submitAcpDraft(surface, pin(evidence));
  await card.getByRole("button", { expanded: false }).first().click();

  // The flagged frame starts picked: its lines as the file holds them, its own line lit and its token marked.
  await expect(frames).toHaveCount(2);
  await expect(frames.nth(1)).toHaveAttribute("data-picked", "");
  await expect(frames.nth(1).locator(".agent-call-flag")).toHaveText("waits here");
  await expect(card.locator(".agent-call-line[data-at]")).toHaveText(
    /^7\s+for \(const session of sessions\) await session\.load\(\);/,
  );
  await expect(card.locator(".agent-call-line mark")).toHaveText("session.load()");
  await expect(card.locator(".agent-call-line")).toHaveCount(7);
  await expect(card.locator("canvas")).toBeVisible();
  await expect(card.locator(".agent-table-row")).toHaveCount(2);

  // Arrow keys step through the frames, and the picked frame's path opens the file at its line.
  await frames.nth(1).locator(".agent-call-frame-head").press("ArrowUp");
  await expect(frames.nth(0)).toHaveAttribute("data-picked", "");
  await expect(frames.nth(0).locator(".agent-call-frame-head")).toBeFocused();
  await expect(card.locator(".agent-call-line[data-at]")).toHaveText(
    /^2\s+await host\.restore\(\);/,
  );
  await card.getByRole("link", { name: "startup.ts:2" }).click();
  await expectRevealed(page, "startup.ts", 2);

  // A correction is another path: its own flagged frame is picked and its table is unsorted, whatever the user did to the one it replaced.
  await card.locator(".agent-table-sort").first().dblclick();
  await expect(card.locator(".agent-table-row").first()).toContainText("b");
  await submitAcpDraft(surface, pin({ ...evidence, change: "Pinned again." }));
  await expect(frames.nth(1)).toHaveAttribute("data-picked", "");
  await expect(card.locator(".agent-table-row").first()).toContainText("a");

  const update = surface.locator(".agent-finding-updated");
  await update.getByRole("button", { expanded: false }).click();
  await expect(update.locator(".agent-finding-detail")).toContainText(evidence.title);
  await expect(update.locator("canvas")).toBeVisible();
  const firstFrame = update.locator(".agent-call-frame").first();
  await firstFrame.locator(".agent-call-frame-head").click();
  await expect(firstFrame).toHaveAttribute("data-picked", "");
  await expect(frames.nth(1)).toHaveAttribute("data-picked", "");
  await update.locator(".agent-table-sort").first().dblclick();
  await expect(update.locator(".agent-table-row").first()).toContainText("b");
  await expect(card.locator(".agent-table-row").first()).toContainText("a");
});

test("a call path's open frame closes at a press, and More lines loads twenty lines of the file a side", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "finding-more-lines");
  const file = join(sessionWorktrees(weavie.workspace)[0]!, "long.ts");
  const long = Array.from({ length: 60 }, (_, index) => `const v${index + 1} = ${index + 1};`);
  await writeFile(file, long.join("\n"));
  const card = surface.locator(".agent-finding");
  const finding = {
    id: "long",
    title: "Thirty feeds thirty-one.",
    path: {
      frames: [
        { path: "long.ts", line: 30, token: "v30", text: "Thirty is set." },
        { path: "long.ts", line: 31, token: "v31", text: "Thirty-one follows." },
      ],
    },
  };
  await submitAcpDraft(surface, `block:claude:pinFinding:${JSON.stringify(finding)}`);
  await card.getByRole("button", { expanded: false }).first().click();
  const frame = card.locator(".agent-call-frame").first();
  const head = frame.locator(".agent-call-frame-head");
  const lines = frame.locator(".agent-call-line");
  const more = (side: string) =>
    frame.locator(`button[title="Show More Lines ${side}"]`, { hasText: "More lines" });

  // The excerpt is lines 26 to 34; each band loads twenty lines on its side and leaves the frame's line marked.
  await expect(lines).toHaveCount(9);
  await more("Above").click();
  await expect(lines).toHaveCount(29);
  await expect(lines.first()).toHaveText(/^6\s*const v6 = 6;/);
  await more("Below").click();
  await expect(lines).toHaveCount(49);
  await expect(lines.last()).toHaveText(/^54\s*const v54 = 54;/);
  await expect(frame.locator(".agent-call-line[data-at] mark")).toHaveText("v30");

  // A press on the open frame closes it, leaving none open; opening it again shows the lines it had loaded.
  await head.click();
  await expect(head).toHaveAttribute("aria-expanded", "false");
  await expect(card.locator(".agent-call-frame[data-picked]")).toHaveCount(0);
  await expect(card.locator(".agent-call-code")).toHaveCount(0);
  await head.click();
  await expect(lines).toHaveCount(49);

  // A file that no longer holds the excerpt there loads nothing, and says so; restored, it loads up to its ends.
  await writeFile(file, `// moved\n${long.join("\n")}`);
  await more("Above").click();
  await expect(page.locator(".toast", { hasText: "long.ts has changed since" })).toBeVisible();
  await expect(lines).toHaveCount(49);
  await writeFile(file, long.join("\n"));
  await more("Above").click();
  await expect(lines).toHaveCount(54);
  await expect(more("Above")).toHaveCount(0);
  await more("Below").click();
  await expect(lines).toHaveCount(60);
  await expect(more("Below")).toHaveCount(0);
});
