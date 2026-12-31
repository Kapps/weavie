import { existsSync } from "node:fs";
import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Locator } from "@playwright/test";
import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { expectRevealed, runCommand } from "../harness/actions";
import { heardWords } from "../harness/agent-pane";
import { iconsOffText } from "../harness/alignment";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { frames } from "../harness/render-budget";
import { drag, wordsBox } from "../harness/text-selection";
import { workflowTool, writeWorkflow } from "../harness/workflows";

const pin = (title: string, detail?: string, change?: string): string =>
  `block:claude:pinFinding:${JSON.stringify({ id: "cause", title, ...(detail ? { detail } : {}), ...(change ? { change } : {}) })}`;

test("a turn's findings are one card that shows one at a time, and a later correction joins its own turn's card", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "agent-findings");
  await writeFile(join(sessionWorktrees(weavie.workspace)[0]!, "startup.ts"), startup);
  const cards = surface.locator(".agent-finding");
  const card = cards.first();
  const count = card.locator(".agent-finding-count");
  const title = card.locator(".agent-finding-title");
  const rows = card.locator("[data-finding-point]");
  const marked = "Start calls <b>restore</b> with {{x}} first.";
  const finding = (id: string, extra: object = {}) =>
    JSON.stringify({ id, title: `Finding ${id}`, ...extra });
  await submitAcpDraft(
    surface,
    // Parallel calls report last first, so the card lists them in this order reversed.
    `block-parallel:claude:pinFinding:${finding("three")}\n${finding("two", { detail: "Only **detail** here." })}\n${finding(
      "one",
      {
        points: [
          {
            head: "Where it starts",
            text: marked,
            where: "startup.ts:2",
            mark: "fix",
            points: [{ head: "Why", text: "Nothing waits." }],
          },
          { head: "Scope", text: "Only on boot." },
        ],
      },
    )}`,
  );

  await expect(cards).toHaveCount(1);
  await expect(count).toHaveText("1 of 3");
  await expect(card.locator(".agent-finding-dot")).toHaveCount(3);
  await expect(title).toHaveText("Finding one");
  // A pin is never drawn as a tool call.
  await expect(
    surface.locator(".agent-entry:not(.agent-tone-user)").getByText("pinFinding"),
  ).toHaveCount(0);

  // A point opens in place and raw HTML stays literal in both states.
  await expect(rows).toHaveCount(2);
  await expect(rows.first().locator(".agent-finding-point-name")).toHaveText("Where it starts");
  await expect(card.locator(".agent-finding-point-preview").first()).toHaveText(marked);
  await expect(rows.first().locator(".agent-finding-mark-fix")).toHaveText("fix");
  await rows.first().click();
  await expect(rows.first()).toHaveAttribute("aria-expanded", "true");
  await rows.nth(1).click();
  await expect(rows.first()).toHaveAttribute("aria-expanded", "false");
  await expect(rows.nth(1)).toHaveAttribute("aria-expanded", "true");
  await rows.nth(1).press("Enter");
  await expect(rows.nth(1)).toHaveAttribute("aria-expanded", "false");

  await workflowTool(surface, "setSetting", {
    key: "agent.findings.collapseOtherPoints",
    value: false,
  });
  await rows.first().click();
  await rows.nth(1).click();
  await expect(rows.first()).toHaveAttribute("aria-expanded", "true");
  await expect(rows.nth(1)).toHaveAttribute("aria-expanded", "true");
  await expect(card.locator(".agent-finding-point-text").first()).toHaveText(marked);
  await expect(card.locator(".agent-finding-subpoint")).toContainText("Nothing waits.");
  await card.getByRole("link", { name: "startup.ts:2" }).click();
  await expectRevealed(page, "startup.ts", 2);

  // ‹ › and the dots change which finding shows; each keeps its open rows.
  await card.getByRole("button", { name: "Next Finding", exact: true }).click();
  await expect(count).toHaveText("2 of 3");
  await expect(card.locator(".agent-finding-detail strong")).toHaveText("detail");
  await card.getByRole("button", { name: /^Finding 3:/ }).click();
  await expect(title).toHaveText("Finding three");
  await expect(card.locator(".agent-finding-detail")).toHaveCount(0);
  await expect(card.getByRole("button", { name: "Next Finding", exact: true })).toBeDisabled();
  await card.getByRole("button", { name: /^Finding 1:/ }).click();
  await expect(rows.first()).toHaveAttribute("aria-expanded", "true");

  // A correction in a later turn is a finding of that turn's card; the card that holds the original reads Updated.
  await submitAcpDraft(
    surface,
    `block:claude:pinFinding:${JSON.stringify({ id: "one", title: "Finding one, corrected", change: "It starts later." })}`,
  );
  const later = cards.nth(1);
  const mark = card.locator(".agent-finding-updated-mark");
  await expect(cards).toHaveCount(2);
  await expect(later.locator(".agent-entry-label")).toHaveText("Finding updated");
  await expect(later.locator(".agent-finding-change")).toHaveText("It starts later.");
  await expect(later.locator(".agent-finding-title")).toHaveText("Finding one, corrected");
  await expect(title).toHaveText("Finding one, corrected");
  await expect(mark).toHaveText("Updated");

  await page.reload();
  await expect(cards).toHaveCount(2);
  // The mark lasts until the user speaks again.
  await expect(mark).toHaveCount(1);
  await submitAcpDraft(surface, "and now?");
  await expect(mark).toHaveCount(0);
});

test.describe("with folded progress", () => {
  test.use({ progressDisplay: "folded", viewport: { width: 1280, height: 800 } });

  test("a long workflow interview shows the current round’s finding beside its question, live and after reload", async ({
    page,
    weavie,
  }) => {
    const surface = await createAcpSession(page, "finding-interview");
    await writeWorkflow(
      sessionWorktrees(weavie.workspace)[0]!,
      "interview",
      "  - id: interview\n    run: { prompt: finding-interview }\n",
    );
    await submitAcpDraft(
      surface,
      'mcp:runCommand:{"id":"weavie.workflow.run","args":{"workflow":"interview","inputs":{}}}',
    );

    const question = surface.locator(".agent-entry-question.agent-entry-waiting");
    const title = (round: number) =>
      surface.locator(".agent-finding-title", { hasText: `Round ${round} finding` });
    for (const round of [1, 2]) {
      await expect(question.locator(".agent-question-title")).toHaveText(
        `Continue round ${round}?`,
      );
      await question.locator(".agent-choice-row").click();
    }

    const expectCurrentRound = async () => {
      await expect(question.locator(".agent-question-title")).toHaveText("Continue round 3?");
      await expect(title(3)).toBeVisible();
      await expect(question.locator(".agent-question-title")).toBeInViewport();
      await expect(question.locator(".agent-choice-row")).toBeInViewport();
      const distance = (await question.boundingBox())!.y - (await title(3).boundingBox())!.y;
      expect(distance).toBeGreaterThan(0);
      expect(distance).toBeLessThan((await surface.locator(".agent-body").boundingBox())!.height);
      await expect(title(1)).not.toBeInViewport();
    };
    await expectCurrentRound();
    await page.reload();
    await expectCurrentRound();
    await question.locator(".agent-choice-row").click();
  });
});

test("the pane header fits its controls and the bordered finding keeps its controls above the title", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "finding-navigation-layout");
  const short = { id: "short", title: "One line" };
  const long = {
    id: "long",
    title: "Replace the reset/ready handshake with a replay that updates only the requesting pane.",
  };
  await submitAcpDraft(
    surface,
    `block-parallel:claude:pinFinding:${JSON.stringify(long)}\n${JSON.stringify(short)}`,
  );
  const card = surface.locator(".agent-finding");
  const title = card.locator(".agent-finding-title");
  const next = card.getByRole("button", { name: "Next Finding", exact: true });
  const previous = card.getByRole("button", { name: "Previous Finding", exact: true });
  const toolbar = card.locator(
    ".agent-finding-labels, .agent-finding-dot, .agent-card-head button svg",
  );
  // Flaked 2026-12-05 06:50 UTC, https://github.com/Kapps/weavie/actions/runs/47490176111/job/145583118175:
  // viewport positions taken mid-turn moved 29px when the turn ended; measure from the card, once settled.
  const box = (locator: Locator) =>
    locator.evaluateAll((items) =>
      items.map((item) => {
        const card = item.closest(".agent-finding")!.getBoundingClientRect();
        const { x, y, width, height } = item.getBoundingClientRect();
        return {
          x: x - card.x + width / 2,
          y: y - card.y + height / 2,
          bottom: y - card.y + height,
        };
      }),
    );
  const positions = () => box(toolbar);

  await expect(surface.getByRole("button", { name: "Run", exact: true })).toBeVisible();
  await expect(title).toHaveText(short.title);
  const accent = await card.evaluate((element) => getComputedStyle(element).borderLeftColor);
  await expect(card).toHaveCSS("border-top", `1px solid ${accent}`);
  const paneHead = surface.locator(".pane-head");
  await expect(paneHead.getByRole("button", { name: /Findings/ })).toBeVisible();
  const headBox = (await paneHead.boundingBox())!;
  for (const control of await paneHead.locator("button:visible, .pane-shortcut:visible").all()) {
    const bounds = (await control.boundingBox())!;
    expect(bounds.y).toBeGreaterThan(headBox.y);
    expect(bounds.y + bounds.height).toBeLessThan(headBox.y + headBox.height - 1);
  }
  await expect(toolbar).toHaveCount(7); // Label row, two dots, and four action icons
  const before = await positions();
  const [label, ...controls] = before;
  for (const control of controls) expect(Math.abs(control.y - label!.y)).toBeLessThanOrEqual(1);
  const shortBox = (await title.boundingBox())!;
  const [shortTitle] = await box(title);
  expect(shortTitle!.y - shortBox.height / 2).toBeGreaterThanOrEqual(
    Math.max(...before.map((item) => item.bottom)),
  );
  expect(shortTitle!.x + shortBox.width / 2).toBeGreaterThan(controls.at(-1)!.x);

  await next.click();
  await expect(title).toHaveText(long.title);
  expect((await title.boundingBox())!.height).toBeGreaterThan(shortBox.height);
  await expect.poll(async () => (await positions()).slice(1)).toEqual(controls);
  await previous.click();
  await expect(title).toHaveText(short.title);
  await expect.poll(positions).toEqual(before);
});

test("Alt+F puts the keys in the card: the arrows step findings and rows, and Ctrl+1 returns to the draft", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "read-findings");
  const draft = surface.locator("[data-agent-composer] textarea");
  const card = surface.locator(".agent-finding");
  const title = card.locator(".agent-finding-title");
  const find = (id: string, extra: object = {}) =>
    JSON.stringify({ id, title: `Finding ${id}`, detail: `Evidence for ${id}`, ...extra });
  const points = [
    { head: "First point", text: "The first point in full." },
    { head: "Second point", text: "The second point in full." },
  ];
  // Parallel calls report last first, so the card lists "one" then "two".
  await submitAcpDraft(
    surface,
    `block-parallel:claude:pinFinding:${find("two", { points })}\n${find("one")}`,
  );
  await expect(card).toHaveAttribute("aria-current", "true");
  await expect(title).toHaveText("Finding one");
  await expect(draft).toBeFocused();
  await draft.fill("unfinished draft");

  const next = card.getByRole("button", { name: "Next Finding", exact: true });
  await expect(next).toHaveAttribute("title", "Next Finding (Right)");
  await expect(card.getByRole("button", { name: "Previous Finding", exact: true })).toHaveAttribute(
    "title",
    "First finding",
  );

  await draft.press("Alt+f");
  await expect(card).toBeFocused();
  await page.keyboard.press("ArrowRight");
  await expect(title).toHaveText("Finding two");
  await expect(next).toHaveAttribute("title", "Last finding");
  await page.keyboard.press("ArrowDown");
  const rows = card.locator("[data-finding-point]");
  await expect(rows.first()).toBeFocused();
  await page.keyboard.press("ArrowDown");
  await expect(rows.nth(1)).toBeFocused();
  await page.keyboard.press("Enter");
  await expect(rows.nth(1)).toHaveAttribute("aria-expanded", "true");
  await expect(card.locator(".agent-finding-point-text")).toHaveText("The second point in full.");
  await page.keyboard.press("ArrowLeft");
  await expect(title).toHaveText("Finding one");
  await page.keyboard.press("Control+1");
  await expect(draft).toBeFocused();
  await expect(draft).toHaveValue("unfinished draft");

  // The buttons name the binding in force, and follow a rebind.
  await writeFile(
    join(weavie.home, ".weavie", "keybindings.json"),
    JSON.stringify([
      { key: "right", command: "-weavie.agent.nextFinding" },
      { key: "l", command: "weavie.agent.nextFinding", when: "agentFindingCardFocused" },
    ]),
  );
  await expect(next).toHaveAttribute("title", "Next Finding (L)");
  await card.locator(".agent-finding-title").click();
  await expect(card).toBeFocused();
  await page.keyboard.press("l");
  await expect(title).toHaveText("Finding two");

  const id = await card.locator(".agent-finding-id").innerText();
  await runCommand(page, "Comment on Finding");
  const comment = page.getByRole("dialog", { name: "Comment on Finding" });
  await comment.getByRole("textbox").fill("verify this");
  await comment.getByRole("button", { name: "Send", exact: true }).click();
  await expect(surface.locator(".agent-markdown", { hasText: "echo: verify this" })).toContainText(
    `Finding “Finding ${id}” (${id})`,
  );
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
  const dialog = page.getByRole("dialog", { name: "Comment on Finding" });
  const comment = dialog.getByRole("textbox", { name: "Comment", exact: true });
  const chips = surface.locator("[data-agent-composer] .agent-attachment-selection");

  // A lone finding has nowhere to step.
  await expect(card.getByRole("button", { name: "Next Finding", exact: true })).toHaveCount(0);
  await card.getByRole("button", { name: "Comment on Finding" }).click();
  await expect(comment).toBeFocused();
  await expect(dialog.getByText("Comment on Finding", { exact: true })).toHaveCount(0);
  await page.keyboard.type("check the merge first");
  await page.keyboard.press("Enter");
  await expect(
    surface.locator(".agent-markdown", { hasText: "echo: check the merge first" }),
  ).toContainText(named);

  // The card last pressed owns the command, so the palette comments on it.
  await card.locator(".agent-finding-title").click();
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
  const detail = await wordsBox(card.locator(".agent-finding-detail p"));
  const middle = detail.y + detail.height / 2;
  // The last line of the card, picked whole: its selection ends in the entry after the card.
  const toolbar = page.getByRole("toolbar", { name: "Selection actions" });
  await page.mouse.click(detail.x + 20, middle, { clickCount: 3 });
  await expect(toolbar).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(toolbar).toHaveCount(0);
  await page.mouse.click(detail.x + 20, middle);
  // From beside the card to the pane after it.
  const edges = (await card.boundingBox())!;
  await drag(page, [edges.x - 4, middle], [edges.x + edges.width + 100, middle]);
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
  const update = aside.locator(".agent-finding").last();
  await expect(update.locator(".agent-entry-label")).toHaveText("Finding updated");
  const inlineTitle = update.getByText(title, { exact: true });
  await expect(inlineTitle).toBeVisible();
  expect(await inlineTitle.evaluate((el) => el.scrollWidth <= el.clientWidth)).toBe(true);

  const cell = update.locator(".agent-table-cell");
  await expect(aside.getByRole("button", { name: "Reply", exact: true })).toBeVisible();
  const attach = page.getByRole("button", { name: "Attach Selection to Prompt", exact: true });
  await cell.click();
  await expect(attach).toBeVisible();
  // Scrolling the selected cell to the edge dismisses its toolbar. Selecting it again opens a new one.
  const clipped = await cell.evaluate((el) => {
    const scroller = el.closest<HTMLElement>(".agent-transcript-scroller")!;
    const edge = scroller.getBoundingClientRect().bottom;
    scroller.scrollBy(0, el.getBoundingClientRect().top - edge + 1);
    const { top, bottom } = el.getBoundingClientRect();
    return top < edge && bottom > edge;
  });
  expect(clipped).toBe(true);
  await expect(attach).toBeHidden();
  await cell.click();
  await frames(page, 2);
  await expect(attach).toBeVisible();
  await attach.click();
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

test("citations open Quick peek and only View in conversation reveals the original card", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "agent-finding-mention");
  const card = surface.locator(".agent-finding");
  await submitAcpDraft(surface, pin("The review opens with no merge check.", "One caller."));
  await expect(card.locator(".agent-finding-title")).toBeVisible();
  expect(await iconsOffText(card.locator(".agent-card-head"))).toEqual([]);

  await submitAcpDraft(
    surface,
    [
      "filler ".repeat(900),
      "- Read `cause` and **`cause`**.",
      "- A previously emphasized *cause* also names the finding.",
      "",
      "| Decision | Evidence |",
      "| --- | --- |",
      "| Review | `cause` |",
      "",
      "Literal cause, **cause**, `other`, and [`cause`](https://example.com).",
      "",
      "```",
      "cause",
      "```",
    ].join("\n"),
  );

  const reply = surface.locator(".agent-entry-result .agent-markdown").last();
  const mentions = reply.locator(".agent-finding-ref");
  await expect(mentions).toHaveText(["cause", "cause", "cause", "cause"]);
  await expect(reply.locator("li strong .agent-finding-ref")).toHaveCount(1);
  const citation = reply.locator("td .agent-finding-ref");
  await expect(citation).toHaveText("cause");
  await expect(reply.getByRole("link", { name: "cause" })).toHaveAttribute(
    "href",
    "https://example.com",
  );
  await expect(reply.locator("pre")).toHaveText(/cause/);
  await expect(card).not.toBeInViewport();

  await citation.focus();
  await expect(citation).toHaveAttribute("title", "The review opens with no merge check.");
  await citation.press("Enter");
  const peek = page.getByRole("dialog", { name: "Quick peek" });
  await expect(peek.getByText("One caller.", { exact: true })).toBeVisible();
  await expect(card).not.toBeInViewport();
  await page.keyboard.press("Escape");
  await expect(peek).toBeHidden();
  await expect(citation).toBeFocused();
  await expect(card).not.toBeInViewport();
  await citation.click();
  await peek.getByRole("button", { name: "View in conversation" }).click();
  await expect(peek).toBeHidden();
  await expect(card).toBeInViewport();

  await expect(card).toBeFocused();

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

  await aside.getByRole("button", { name: "Reply", exact: true }).click();
  const replyBox = aside.getByRole("textbox", { name: "Reply to BTW" });
  await replyBox.fill(pin("The preview takes another path.", "Two callers in the BTW."));
  await replyBox.press("Enter");
  await expect(aside.locator(".agent-finding-title")).toHaveText("The preview takes another path.");
  await surface.getByRole("button", { name: /^Findings\b/ }).click();
  const activity = page.getByRole("region", { name: "Finding activity" });
  await expect(activity.getByRole("article")).toHaveCount(2);
  await activity.getByRole("button", { name: /The review opens/ }).click();
  await expect(activity.locator(".agent-finding-detail")).toHaveText("One caller.");
  await activity.getByRole("button", { name: /The preview takes/ }).click();
  await expect(activity.locator(".agent-finding-detail")).toHaveText("Two callers in the BTW.");
  await activity.getByRole("button", { name: "View in conversation" }).click();
  const sideCard = page.locator(".editor-agent-view .agent-finding");
  await expect(sideCard.locator(".agent-finding-title")).toHaveText(
    "The preview takes another path.",
  );
  await expect(sideCard.locator(".agent-finding-detail")).toBeInViewport();
  await expect(sideCard).toBeFocused();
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
  const card = surface.locator(".agent-finding").first();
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

  const update = surface.locator(".agent-finding").nth(1);
  await expect(update.locator(".agent-finding-title")).toHaveText(evidence.title);
  await expect(update.locator(".agent-finding-change")).toHaveText("Pinned again.");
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

test("Play shows a card one word at a time over its head while nothing in the pane moves", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "play-findings");
  const draft = surface.locator("[data-agent-composer] textarea");
  const card = surface.locator(".agent-finding");
  const band = card.locator(".agent-play-band");
  const finding = {
    id: "slow",
    title: "The window waits for every session.",
    points: [{ head: "Where", text: "Start awaits each restore in turn.", where: "startup.ts:2" }],
  };
  await submitAcpDraft(surface, `block:claude:pinFinding:${JSON.stringify(finding)}`);
  await expect(card).toBeVisible();
  const rows = surface.locator(".agent-virtual-row");
  const boxes = () =>
    rows.evaluateAll((all) => all.map((row) => JSON.stringify(row.getBoundingClientRect())));
  await expect(surface.getByRole("button", { name: "Run", exact: true })).toBeVisible();
  await draft.fill("kept draft");
  // The card's body opens over a transition; the rows are still only once it has run.
  await expect(card.locator("[data-finding-point]")).toBeVisible();
  await card.evaluate((element) =>
    Promise.all(element.getAnimations({ subtree: true }).map((animation) => animation.finished)),
  );
  await frames(page, 2);
  const before = await boxes();

  const listening = heardWords(page, ".agent-finding .agent-play-band", 1500);
  await card.getByRole("button", { name: "Play Finding", exact: true }).click();
  await expect(card).toHaveAttribute("data-playing", "");
  await expect(band).not.toHaveText("");
  const seen = await listening;
  expect(seen.slice(0, 3)).toEqual(["The", "window", "waits"]);
  expect(await boxes()).toEqual(before);

  // Space pauses on the word shown, a little before where it was; another key stops and does nothing else.
  await page.keyboard.press(" ");
  const paused = await band.textContent();
  await page.waitForTimeout(400);
  await expect(band).toHaveText(paused!);
  await page.keyboard.press("x");
  await expect(card).not.toHaveAttribute("data-playing");
  await expect(band).toHaveCount(0);
  await expect(draft).toHaveValue("kept draft");
  expect(await boxes()).toEqual(before);

  // Space on a point row plays the card and leaves the row closed; Enter is what opens a row.
  const point = card.locator("[data-finding-point]");
  await point.focus();
  await page.keyboard.press(" ");
  await expect(band).toHaveCount(1);
  await expect(point).toHaveAttribute("aria-expanded", "false");
  await page.keyboard.press("x");
  await expect(band).toHaveCount(0);
  await expect(point).toHaveAttribute("aria-expanded", "false");

  // A press anywhere stops it too, and is spent on that.
  await card.getByRole("button", { name: "Play Finding", exact: true }).click();
  await expect(band).toHaveCount(1);
  await draft.click();
  await expect(band).toHaveCount(0);
  await expect(draft).toHaveValue("kept draft");

  // Results plays its prose and leaves out its table and code.
  await submitAcpDraft(
    surface,
    "Plain words first.\n\n| cell | other |\n|---|---|\n| tabled | x |\n\nThen `coded` and more.",
  );
  const results = surface.locator(".agent-entry-result").last();
  await expect(results.locator("table")).toBeVisible();
  const hearing = heardWords(page, ".agent-entry-result .agent-play-band", 3000);
  await results.getByRole("button", { name: "Play Results", exact: true }).click();
  await expect(results.locator(".agent-play-band")).toHaveCount(1);
  const heard = await hearing;
  expect(heard).toContain("Plain");
  expect(heard).toContain("Then");
  expect(heard).not.toContain("tabled");
  expect(heard).not.toContain("coded");
  const resultBand = results.locator(".agent-play-band");
  await page.keyboard.press("Escape");
  await expect(resultBand).toHaveCount(0);

  // Play Results is a command: it plays the latest Results reply.
  await runCommand(page, "Play Results");
  await expect(resultBand).toHaveCount(1);
  await page.keyboard.press("x");
  await expect(resultBand).toHaveCount(0);
});

test("Play reads formatted point text and the finding’s detail in order", async ({ page }) => {
  const surface = await createAcpSession(page, "play-detail");
  const card = surface.locator(".agent-finding");
  const finding = {
    id: "detail",
    title: "Short title.",
    points: [
      { head: "Reference", text: "See **details** in [the guide](https://example.com/guide)." },
    ],
    detail: "- Evidence `coded` follows.",
  };
  await submitAcpDraft(surface, `block:claude:pinFinding:${JSON.stringify(finding)}`);
  await expect(card.locator(".agent-markdown li")).toBeVisible();
  const hearing = heardWords(page, ".agent-finding .agent-play-band", 4500);
  await card.getByRole("button", { name: "Play Finding", exact: true }).click();
  const heard = await hearing;
  expect(heard).toEqual([
    "Short",
    "title.",
    "Reference.",
    "See",
    "details",
    "in",
    "the",
    "guide.",
    "Evidence",
    "follows.",
  ]);
});

test("playing a finding without plain sentences offers the plain-language setting, and Turn on sets it", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "plain-language-tip");
  const card = surface.locator(".agent-finding");
  const tip = page.locator(".suggestion", { hasText: "Plain language for Play?" });
  await submitAcpDraft(
    surface,
    `block:claude:pinFinding:${JSON.stringify({ id: "code", title: "ReadOperationAsync has one caller." })}`,
  );
  await expect(card).toBeVisible();
  await expect(tip).toHaveCount(0);

  await card.getByRole("button", { name: "Play Finding", exact: true }).click();
  await page.keyboard.press("x");
  await expect(tip).toBeVisible();
  await tip.getByRole("button", { name: "Turn on", exact: true }).click();
  await expect(tip).toHaveCount(0);
  await expect(
    page.locator(".toast", { hasText: "Agents give findings in plain language" }),
  ).toBeVisible();
});

test("finding point links open from the preview and expanded text without toggling the row", async ({
  page,
  context,
}) => {
  const url = "https://example.com/guide";
  await context.route(url, (route) => route.fulfill({ body: "Guide", contentType: "text/plain" }));
  const surface = await createAcpSession(page, "finding-point-links");
  const points = [
    {
      head: "Reference",
      text: `See **details** in [the guide](${url}).`,
      points: [{ head: "Nested", text: "Read the `appendix`." }],
    },
  ];
  await submitAcpDraft(
    surface,
    `block:claude:pinFinding:${JSON.stringify({ id: "reference", title: "Guide", points })}`,
  );
  const point = surface.locator(".agent-finding-point");
  const toggle = point.getByRole("button", { name: "Reference" });
  const link = point.getByRole("link", { name: "the guide" });
  const preview = point.locator(".agent-finding-point-preview");
  await expect(preview.locator("strong")).toHaveText("details");
  await expect(preview).toHaveText("See details in the guide.");

  const follow = async (activate: () => Promise<void>) => {
    const [guide] = await Promise.all([context.waitForEvent("page"), activate()]);
    await expect(guide).toHaveURL(url);
    await guide.close();
  };
  // Tab reaches a preview's link once the browser has reported the link visible.
  await expect(link).toHaveAttribute("tabindex", "0");
  await toggle.focus();
  await page.keyboard.press("Tab");
  await expect(link).toBeFocused();
  await follow(() => link.click());
  await expect(toggle).toHaveAttribute("aria-expanded", "false");

  // The toggle covers the ordinary preview text and leaves the link its own target.
  const words = (await preview.locator("strong").boundingBox())!;
  await page.mouse.click(words.x + words.width / 2, words.y + words.height / 2);
  await expect(point.locator(".agent-finding-point-text strong")).toHaveText("details");
  await expect(point.locator(".agent-finding-subpoint code")).toHaveText("appendix");
  await follow(() => link.press("Enter"));
  await expect(toggle).toHaveAttribute("aria-expanded", "true");
});

test("a clipped point keeps its first line and only visible links take keyboard focus", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "clipped-point");
  const points = [
    {
      head: "References",
      text: `[First](https://example.com/a) ${"words ".repeat(180)} [Last](https://example.com/b)`,
    },
    { head: "Next point", text: "No links." },
  ];
  await submitAcpDraft(
    surface,
    `block:claude:pinFinding:${JSON.stringify({ id: "clipped", title: "Links", points })}`,
  );
  const row = surface.locator(".agent-finding-point-row").first();
  const toggle = row.getByRole("button");
  const preview = row.locator(".agent-finding-point-preview");
  const first = preview.getByRole("link", { name: "First" });
  await expect(preview).toHaveCSS("-webkit-line-clamp", "1");
  await page.mouse.move(0, 0);
  const background = () => row.evaluate((el) => getComputedStyle(el).backgroundColor);
  const idle = await background();
  await toggle.click();
  await page.mouse.move(0, 0);
  await expect(toggle).toBeFocused();
  await expect.poll(background).toBe(idle);
  await toggle.press("Enter");
  await expect(first).toHaveJSProperty("tabIndex", 0);
  await page.keyboard.press("Tab");
  await expect(first).toBeFocused();
  await expect.poll(background).not.toBe(idle);
  await page.keyboard.press("Tab");
  await expect(surface.getByRole("button", { name: "Next point" })).toBeFocused();
  await expect(preview).toHaveJSProperty("scrollTop", 0);
  await toggle.press("Enter");
  await page.keyboard.press("Tab");
  await page.keyboard.press("Tab");
  await expect(surface.getByRole("link", { name: "Last" })).toBeFocused();
});

test("in a narrow pane a collapsed point's head and preview each keep one line", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "narrow-findings");
  const text =
    "A sentence long enough to fill the row twice over at any narrow width the pane takes.";
  const heads = [
    "Start waits on each restore",
    "Restore is slow",
    "Nothing caches it",
    "The fix is one await",
  ];
  const points = heads.map((head, i) => ({
    head,
    text,
    ...(i === 1 ? { mark: "unverified" } : {}),
  }));
  await submitAcpDraft(
    surface,
    `block:claude:pinFinding:${JSON.stringify({ id: "n", title: "Narrow", points })}`,
  );
  const card = surface.locator(".agent-finding");
  await expect(card.locator("[data-finding-point]")).toHaveCount(heads.length);
  await card.evaluate((element) => {
    (element as HTMLElement).style.width = "300px";
  });

  const lines = await card
    .locator(".agent-finding-point-head, .agent-finding-point-preview")
    .evaluateAll((spans) =>
      spans.map((span) =>
        Math.round(
          span.getBoundingClientRect().height /
            Number.parseFloat(getComputedStyle(span).lineHeight),
        ),
      ),
    );
  expect(lines).toEqual(heads.flatMap(() => [1, 1]));
});

test("opening a point below an open one keeps the clicked head where it was", async ({ page }) => {
  const surface = await createAcpSession(page, "held-point");
  const text = "A sentence long enough to wrap across the pane a few times over. ".repeat(12);
  const points = Array.from({ length: 8 }, (_, i) => ({ head: `Point ${i + 1}`, text }));
  await submitAcpDraft(
    surface,
    `block:claude:pinFinding:${JSON.stringify({ id: "tall", title: "Tall", points })}`,
  );
  const rows = surface.locator(".agent-finding [data-finding-point]");
  await expect(rows).toHaveCount(points.length);
  await rows.first().click();
  await expect(rows.first()).toHaveAttribute("aria-expanded", "true");

  const target = rows.nth(5);
  await target.scrollIntoViewIfNeeded();
  await frames(page, 2);
  const before = (await target.boundingBox())!.y;
  await target.click();
  await expect(rows.first()).toHaveAttribute("aria-expanded", "false");
  await expect(target).toHaveAttribute("aria-expanded", "true");
  await frames(page, 4);
  expect((await target.boundingBox())!.y).toBeCloseTo(before, 0);
});
