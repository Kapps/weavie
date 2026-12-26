import { rm, writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Locator, Page } from "@playwright/test";
import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { clickPoint, openFile } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { expectFullCodeWidth, expectOversizedReplyHandle } from "../harness/inline-reply-layout";
import { deferredPhase, describeSample, frames, measureRender } from "../harness/render-budget";
import { drag, wordsBox } from "../harness/text-selection";
import { decodeTestWebSocketMessage } from "../harness/websocket-codec";

// Scrolling a twelve-block walkthrough top to bottom: layout is read to mount blocks and find the current stop.
const NOTCHES = 60;
const READS_PER_NOTCH = 1;

const claims = [
  "export class Claims {",
  "  private staged = new Map<string, string>();",
  "  private find = (id: string) => id;",
  "  private bound = false;",
  "  stage(operation: string): string {",
  "    const token = `weavie-block:${Math.random()}`;",
  "    this.staged.set(token, operation);",
  "    return token;",
  "  }",
  "}",
  "",
].join("\n");

const published = {
  id: "claims",
  title: "How a chart lands on its own row",
  problem: "A tool call and its row arrive apart.\n\nSo how does Weavie know a row is the chart's?",
  gist: "The tool holds the chart under a random ticket and hands the ticket back.",
  example: 'showBlock { id: "p95" }',
  stops: [
    {
      id: "stage",
      name: "Waiting room",
      title: "The waiting room",
      lead: "A dictionary from ticket to the held chart.",
      code: [
        {
          path: "claims.ts",
          from: 1,
          to: 10,
          folds: [{ from: 3, to: 4, label: "lookups the conversation supplies" }],
          notes: [
            { line: 6, token: "Math.random()", text: "Nothing else in a result looks like it" },
            { line: 10, token: "}", text: "The class ends here" },
          ],
        },
      ],
      state: {
        cells: [
          { label: "Waiting for a row", value: "p95" },
          { label: "Saved", value: "" },
        ],
        note: "One chart waits.",
      },
      predict: {
        question: "Do two parallel charts collide?",
        answer: "No: each has its own ticket.",
      },
    },
    {
      id: "take",
      name: "Take",
      title: "A row comes back",
      lead: "The row that carries the ticket takes the chart.",
      code: [{ path: "claims.ts", from: 5, to: 9 }],
    },
  ],
};

async function publish(page: Page, weavie: { workspace: string }, branch: string) {
  const surface = await createAcpSession(page, branch);
  const worktree = sessionWorktrees(weavie.workspace)[0]!;
  await writeFile(join(worktree, "claims.ts"), claims);
  await submitAcpDraft(surface, `block:claude:publishWalkthrough:${JSON.stringify(published)}`);
  const card = surface.locator('[data-agent-walkthrough="claims"]');
  await expect(card.locator(".agent-card-head")).toContainText(
    "Walkthrough · How a chart lands on its own row",
  );
  return { surface, card, worktree };
}

const tab = (page: Page): Locator => page.locator(".walkthrough-page");

async function resizeAnsweredReply(reply: Locator) {
  // The Reply row contributes to the card's height when the turn finishes.
  await expect(reply.getByRole("button", { name: "Reply", exact: true })).toBeVisible();
  const before = (await reply.boundingBox())!;
  await reply.getByRole("button", { name: "Resize Inline Reply" }).press("ArrowDown");
  await expect
    .poll(async () => (await reply.boundingBox())!.height)
    .toBeCloseTo(before.height + 40, 0);
  return before;
}

// Monaco splits a marked token across its highlighting spans.
const marked = async (block: Locator): Promise<string> =>
  (await block.locator(".walkthrough-mark").allTextContents()).join("");

test("a published walkthrough reads as stops through real code, with its stops along the bottom", async ({
  page,
  weavie,
}) => {
  const { card } = await publish(page, weavie, "walkthrough-read");
  await expect(card.locator(".walkthrough-stop-row")).toHaveText([
    /1The waiting room/,
    /2A row comes back/,
  ]);

  await card.locator(".walkthrough-stop-row").nth(1).click();
  const page_ = tab(page);
  // The tab opens at the stop picked, and the strip follows the reader.
  await expect(page_.locator(".walkthrough-strip-stop").nth(1)).toHaveClass(/is-current/);
  await expect(page_.locator(".walkthrough-title")).toHaveText("How a chart lands on its own row");
  await expect(page.locator(".editor-tab.active")).toContainText(
    "How a chart lands on its own row",
  );
  await expect(page_.locator(".walkthrough-strip-stop")).toHaveText([
    /1\s*Waiting room/,
    /2\s*Take/,
  ]);

  const block = page_.locator(".walkthrough-code").first();
  await expect(block.locator(".walkthrough-file")).toContainText("claims.ts");
  await expect(block.locator(".walkthrough-note")).toHaveText([
    "Nothing else in a result looks like it",
    "The class ends here",
  ]);
  await expect.poll(() => marked(block)).toBe("Math.random()}");
  // A note under the block's last line is drawn, though the line after it is hidden.
  await block.scrollIntoViewIfNeeded();
  await expect(
    block.locator(".walkthrough-note", { hasText: "The class ends here" }),
  ).toBeInViewport();
  await expect(block.locator(".view-lines")).not.toContainText("private bound");
  await clickPoint(
    page,
    block.locator(".code-band", { hasText: "2 lines · lookups the conversation supplies" }),
  );
  await expect(block.locator(".view-lines")).toContainText("private bound");

  await expect(page_.locator(".walkthrough-state")).toContainText("Waiting for a row");
  await expect(page_.locator(".walkthrough-state")).toContainText("nothing");
  await page_.getByRole("button", { name: "Show the Answer" }).click();
  await expect(page_.locator(".walkthrough-answer")).toHaveText("No: each has its own ticket.");

  await page_.locator(".walkthrough-strip-stop").first().click();
  await expect(page_.locator(".walkthrough-strip-stop").first()).toHaveClass(/is-current/);
});

test("an update marks the stops the change altered and paints the diff", async ({
  page,
  weavie,
}) => {
  const { surface, card, worktree } = await publish(page, weavie, "walkthrough-update");
  await writeFile(
    join(worktree, "claims.ts"),
    claims.replace("Math.random()", "crypto.randomUUID()"),
  );
  const update = {
    id: "claims",
    change: "Tickets come from randomUUID.",
    stops: [
      {
        id: "stage",
        effect: "changed",
        note: "Was: Math.random. Now: a UUID.",
        code: [
          {
            path: "claims.ts",
            from: 1,
            to: 10,
            notes: [{ line: 6, token: "crypto.randomUUID()", text: "A UUID" }],
          },
        ],
      },
      { id: "take", effect: "affected", note: "The ticket is longer now." },
    ],
  };
  await submitAcpDraft(surface, `block:codex:updateWalkthrough:${JSON.stringify(update)}`);
  await expect(card.locator(".walkthrough-tag")).toHaveText(["changed", "plays out differently"]);

  await card.getByRole("button", { name: "Open", exact: true }).click();
  const page_ = tab(page);
  await expect(page_.locator(".walkthrough-update")).toContainText("Tickets come from randomUUID.");
  await expect(page_.locator(".walkthrough-strip .walkthrough-dot")).toHaveCount(2);
  const block = page_.locator(".walkthrough-code").first();
  await expect.poll(() => marked(block)).toBe("crypto.randomUUID()");
  await expect(block.locator(".weavie-inline-removed")).toContainText("Math.random()");
});

test("selecting text in a walkthrough asks a side question answered under it", async ({
  page,
  weavie,
}) => {
  const { surface, card } = await publish(page, weavie, "walkthrough-ask");
  await card.getByRole("button", { name: "Open", exact: true }).click();
  const page_ = tab(page);
  const gist = page_.locator('[data-place="gist"]');
  await expect(gist).toContainText("random ticket");

  await askAbout(page, gist, "random ticket", "Why random?");

  const question = page_.locator("[data-walkthrough-question]");
  await expect(question.locator(".agent-card-head")).toContainText("Why random?");
  await expect(question.locator(".walkthrough-quote")).toHaveText("random ticket");
  await expect(question).toContainText("echo: Why random?");
  const reply = question.locator(".agent-card");
  const before = await resizeAnsweredReply(reply);
  const column = (await page_.locator(".walkthrough-stop").first().boundingBox())!;
  expect(before.x).toBeCloseTo(column.x, 0);
  expect(before.width).toBeCloseTo(column.width, 0);
  await openFile(page, "hello.ts");
  await expect(reply).toHaveCount(0);
  await page.locator(".editor-tab", { hasText: published.title }).click();
  await expect
    .poll(async () => (await reply.boundingBox())!.height)
    .toBeCloseTo(before.height + 40, 0);
  await expectOversizedReplyHandle(reply, page.locator(".walkthrough-tab"));
  await expect(question.getByRole("button", { name: "Reply", exact: true })).toBeVisible();
  await expect(surface.locator(".agent-entry-aside, [data-agent-aside]")).toHaveCount(0);

  await question.getByRole("button", { name: "Collapse Why random?" }).click();
  await expect(question.locator(".walkthrough-quote")).toBeHidden();
  await expect(question.locator(".agent-card-head")).toContainText("Why random?");

  // A question about the prediction is answered under it too.
  const predict = page_.locator('[data-place="stage/predict"]');
  await askAbout(page, predict, "parallel charts", "Why ask?");
  const asked = page_.locator("[data-walkthrough-question]", { hasText: "Why ask?" });
  await expect(asked).toContainText("echo: Why ask?");
  expect((await asked.boundingBox())!.y).toBeGreaterThan((await predict.boundingBox())!.y);
});

test("rewinding a later prompt preserves a walkthrough question's resized height", async ({
  page,
  weavie,
}) => {
  const { surface, card } = await publish(page, weavie, "walkthrough-rewind");
  await card.getByRole("button", { name: "Open", exact: true }).click();
  await askAbout(page, tab(page).locator('[data-place="gist"]'), "random ticket", "Why random?");
  const question = tab(page).locator("[data-walkthrough-question]");
  await expect(question).toContainText("echo: Why random?");
  await question.getByRole("button", { name: "Resize Inline Reply" }).press("ArrowDown");
  const body = question.locator(".inline-reply-body");
  await expect(body).toHaveAttribute("data-sized", "");
  const height = await body.evaluate((element) => element.getBoundingClientRect().height);

  for (const prompt of ["keep this turn", "later prompt"]) {
    await submitAcpDraft(surface, prompt);
    await expect(surface).toContainText(`echo: ${prompt}`);
    await expect(surface.locator(".agent-working")).toHaveCount(0);
  }
  await submitAcpDraft(surface, "/rewind");
  await expect(surface.locator("[data-agent-composer] textarea")).toHaveValue("later prompt");
  await expect(question).toContainText("echo: Why random?");
  await expect(body).toHaveAttribute("data-sized", "");
  await expect
    .poll(() => body.evaluate((element) => element.getBoundingClientRect().height))
    .toBe(height);
});

// Selects `text` in `within` as a reader's drag does, and asks `question` about it.
async function askAbout(page: Page, within: Locator, text: string, question: string) {
  await within.evaluate((element, wanted) => {
    const walker = document.createTreeWalker(element, NodeFilter.SHOW_TEXT);
    let node = walker.nextNode();
    while (node !== null && !node.textContent!.includes(wanted)) node = walker.nextNode();
    const start = node!.textContent!.indexOf(wanted);
    const range = document.createRange();
    range.setStart(node!, start);
    range.setEnd(node!, start + wanted.length);
    getSelection()!.removeAllRanges();
    getSelection()!.addRange(range);
    element.dispatchEvent(new PointerEvent("pointerup", { bubbles: true }));
  }, text);
  await page.getByRole("button", { name: "Comment on Selection" }).click();
  await page.getByRole("textbox", { name: "Comment" }).fill(question);
  await page.getByRole("button", { name: "Send", exact: true }).click();
}

test("a whole line picked in a walkthrough is asked about where it stands", async ({
  page,
  weavie,
}) => {
  const { surface, card } = await publish(page, weavie, "walkthrough-whole-line");
  await card.getByRole("button", { name: "Open", exact: true }).click();
  const walkthrough = tab(page);
  const comment = page.getByRole("button", { name: "Comment on Selection" });
  const gist = await wordsBox(walkthrough.locator('[data-place="gist"] p'));
  const middle = gist.y + gist.height / 2;
  await page.mouse.click(gist.x + 20, middle, { clickCount: 3 });
  await expect(comment).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(comment).toHaveCount(0);
  // Released over the agent pane.
  const pane = (await surface.boundingBox())!;
  await page.evaluate(() => getSelection()!.removeAllRanges());
  await drag(page, [gist.right, middle], [pane.x + pane.width / 2, middle]);
  await expect(comment).toBeVisible();
  expect(await page.evaluate(() => getSelection()!.toString())).toBe(published.gist);

  // The block after the note is another place, where the whole line's selection ends.
  const state = walkthrough.locator('[data-place="stage/state"]');
  await state.locator("p").click({ clickCount: 3 });
  await comment.click();
  await page.getByRole("textbox", { name: "Comment" }).fill("Why one?");
  await page.getByRole("button", { name: "Send", exact: true }).click();
  await expect(
    walkthrough.locator('[data-place="stage/state"] + [data-walkthrough-question]'),
  ).toContainText("Why one?");
});

test("a question about code sits under the line it was asked about", async ({ page, weavie }) => {
  await page.setViewportSize({ width: 2400, height: 900 });
  const { card } = await publish(page, weavie, "walkthrough-ask-code");
  await card.getByRole("button", { name: "Open", exact: true }).click();
  const block = tab(page).locator(".walkthrough-code").first();
  await expect.poll(() => marked(block)).toBe("Math.random()}");

  // Two lines: the card, its quote and its mark go with the last.
  await block.locator(".view-line", { hasText: "const token" }).click();
  await page.keyboard.press("Home");
  await page.keyboard.press("Shift+ArrowDown");
  await page.keyboard.press("Shift+End");
  await page.getByRole("button", { name: "Comment on Selection" }).click();
  await page.getByRole("textbox", { name: "Comment" }).fill("Why a map?");
  await page.getByRole("button", { name: "Send", exact: true }).click();

  const question = block.locator("[data-walkthrough-question]");
  await expect(question.locator(".agent-card-head")).toContainText("Why a map?");
  await expect(question.locator(".walkthrough-quote")).toHaveText(
    "this.staged.set(token, operation);",
  );
  await expect(question).toContainText("echo: Why a map?");
  const reply = question.locator(".agent-card");
  await expectFullCodeWidth(reply);
  const before = await resizeAnsweredReply(reply);
  expect(before.width).toBeGreaterThan(760);
  await expect
    .poll(async () =>
      // Monaco draws spaces as non-breaking ones.
      (await block.locator(".walkthrough-asked").allTextContents())
        .join("")
        .replace(/\u00a0/g, " "),
    )
    .toBe("this.staged.set(token, operation);");
  // Under line 7, the one selected, and above line 8, read in one frame: Monaco replaces its line
  // elements as the question's zone grows, so a line found in one call can be gone by the next.
  await expect
    .poll(() =>
      block.evaluate((code) => {
        const top = (text: string) =>
          [...code.querySelectorAll(".view-line")]
            .find((line) => line.textContent!.replace(/\u00a0/g, " ").includes(text))
            ?.getBoundingClientRect().top ?? Number.NaN;
        const question = code.querySelector("[data-walkthrough-question]")!;
        const at = question.getBoundingClientRect().top;
        return top("this.staged.set") < at && at < top("return token");
      }),
    )
    .toBe(true);
  // The code block grows to its content height. Only the walkthrough should scroll to follow the handle.
  const innerScroll = await block.evaluateHandle((element) => {
    const editor = window
      .__WEAVIE_MONACO__!.editor.getEditors()
      .find(
        (candidate) =>
          candidate.getContainerDomNode() === element.querySelector(".walkthrough-editor"),
      )!;
    const positions = new Set<number>();
    const subscription = editor.onDidScrollChange((event) => {
      if (event.scrollTopChanged) positions.add(event.scrollTop);
    });
    return { positions, subscription };
  });
  await expectOversizedReplyHandle(reply, page.locator(".walkthrough-tab"));
  expect(
    await innerScroll.evaluate(({ positions, subscription }) => {
      subscription.dispose();
      return [...positions].filter((top) => top !== 0);
    }),
  ).toEqual([]);
});

test.describe("a file changes while its walkthrough source is loading", () => {
  let sources: (() => void)[];
  let hold: boolean;
  let changes: string[];
  test.use({
    preNavigate: {
      async run(page) {
        sources = [];
        changes = [];
        hold = true;
        await page.routeWebSocket("**/*", (socket) => {
          const server = socket.connectToServer();
          server.onMessage((data) => {
            const message = JSON.parse(decodeTestWebSocketMessage(data));
            if (hold && message.feature === "agent" && message.name === "walkthroughSource") {
              sources.push(() => socket.send(data));
              return;
            }
            socket.send(data);
            if (message.feature === "files" && message.name === "changed") {
              for (const change of message.payload.changes) {
                if (change.path.endsWith("claims.ts")) changes.push(change.kind);
              }
            }
          });
        });
      },
    },
  });

  test("the replacement editor owns its keyboard context", async ({ page, weavie }) => {
    const { card, worktree } = await publish(page, weavie, "walkthrough-overlap");
    // Deletions are reported for indexed files. Publishing needs only the file on disk.
    const search = page.locator(".tb-omnibar-input");
    await search.click();
    await search.fill("claims.ts");
    await expect(page.locator(".tb-omnibar-row", { hasText: "claims.ts" })).toBeVisible();
    await search.press("Escape");
    const collisions: string[] = [];
    page.on("console", (message) => {
      if (message.text().includes("Element already has context attribute: walkthrough-editor"))
        collisions.push(message.text());
    });
    await card.getByRole("button", { name: "Open", exact: true }).click();
    await expect.poll(() => sources.length).toBeGreaterThan(0);
    const file = join(worktree, "claims.ts");
    await rm(file);
    await expect.poll(() => changes).toContain("deleted");
    const afterDelete = changes.length;
    await writeFile(file, claims);
    await expect.poll(() => changes.slice(afterDelete)).toContain("added");
    hold = false;
    for (const deliver of sources) deliver();

    const block = tab(page).locator(".walkthrough-code").first();
    await expect.poll(() => marked(block)).toBe("Math.random()}");
    await block.locator(".view-line", { hasText: "const token" }).click();
    await page.keyboard.press("Home");
    await page.keyboard.press("Shift+End");
    await expect(page.getByRole("button", { name: "Comment on Selection" })).toBeVisible();
    expect(collisions).toEqual([]);
  });
});

// Flaked 2026-12-03 01:14 UTC, https://github.com/Kapps/weavie/actions/runs/47008322272: Stop landed while the side
// conversation was still opening, which failed it with no Reply. Stop before opening now stops the unsent prompt.
// Flaked again 2026-12-09 06:59 UTC, https://github.com/Kapps/weavie/actions/runs/48246517232: same "Side conversation
// interrupted" failure on main while that fix sat unmerged behind a conflict; merged main into it to land it.
test("a BTW card's Stop ends its turn and leaves the main conversation alone", async ({ page }) => {
  const surface = await createAcpSession(page, "walkthrough-stop-btw");
  await submitAcpDraft(surface, "/btw hold");
  const aside = surface.locator("[data-agent-aside]");
  const stop = aside.getByRole("button", { name: "Stop", exact: true });
  await expect(stop).toBeVisible();
  // Playwright clicks a transparent button, so its opacity is what proves a reader can see it.
  await expect(stop).toHaveCSS("opacity", "1");
  await stop.click();
  await expect(stop).toHaveCount(0);
  await expect(aside.getByRole("button", { name: "Reply" })).toBeVisible();
});

test("a deleted file shows the code the walkthrough recorded", async ({ page, weavie }) => {
  const { card, worktree } = await publish(page, weavie, "walkthrough-deleted");
  await rm(join(worktree, "claims.ts"));
  await card.getByRole("button", { name: "Open", exact: true }).click();
  const blocks = tab(page).locator(".walkthrough-code");
  await expect(blocks.first().locator(".walkthrough-notice")).toHaveText(
    "Deleted since this walkthrough recorded it",
  );
  await expect(blocks.first().locator(".view-lines")).toContainText("export class Claims");
  await blocks.nth(1).scrollIntoViewIfNeeded();
  await expect(blocks.nth(1).locator(".view-lines")).toContainText("stage(operation");
  await expect(blocks.nth(1).locator(".walkthrough-notice")).toHaveText(
    "Deleted since this walkthrough recorded it",
  );

  // Restored and deleted again with the tab open, the block follows the file.
  await writeFile(join(worktree, "claims.ts"), claims);
  await expect(blocks.first().locator(".walkthrough-notice")).toHaveCount(0);
  await rm(join(worktree, "claims.ts"));
  await expect(blocks.first().locator(".walkthrough-notice")).toHaveText(
    "Deleted since this walkthrough recorded it",
  );
});

test("the review bar stays with its file, not over a walkthrough tab", async ({ page, weavie }) => {
  const { surface, card, worktree } = await publish(page, weavie, "walkthrough-review-bar");
  await submitAcpDraft(surface, `fs:${join(worktree, "notes.txt")}`);
  await expect(surface).toContainText("fs: written through ACP");
  await openFile(page, "notes.txt");
  const bar = page.locator(".weavie-inline-toolbar");
  await expect(bar).toBeVisible();

  await card.getByRole("button", { name: "Open", exact: true }).click();
  await expect(tab(page)).toBeVisible();
  await expect(bar).toHaveCount(0);
});

test.describe("render budget", () => {
  test.use({ preNavigate: deferredPhase });

  test("scrolling a walkthrough of twelve blocks rebuilds nothing it already drew @perf", async ({
    page,
    weavie,
  }) => {
    const surface = await createAcpSession(page, "walkthrough-budget");
    const worktree = sessionWorktrees(weavie.workspace)[0]!;
    await writeFile(join(worktree, "claims.ts"), claims);
    const stops = Array.from({ length: 12 }, (_, index) => ({
      id: `s${index}`,
      name: `Stop ${index}`,
      title: `Stop ${index}`,
      lead: "Read it.",
      code: [
        {
          path: "claims.ts",
          from: 1,
          to: 10,
          notes: [{ line: 6, token: "Math.random()", text: "A note" }],
        },
      ],
    }));
    await submitAcpDraft(
      surface,
      `block:claude:publishWalkthrough:${JSON.stringify({ ...published, stops })}`,
    );
    await surface
      .locator('[data-agent-walkthrough="claims"]')
      .getByRole("button", { name: "Open", exact: true })
      .click();
    const page_ = tab(page);
    await expect(page_.locator(".walkthrough-note").first()).toBeVisible();
    await page_.hover();
    const sample = await measureRender(page, NOTCHES, NOTCHES * READS_PER_NOTCH, async () => {
      await page.mouse.wheel(0, 120);
      await frames(page, 1);
    });
    const report = describeSample(sample);
    expect(sample.removed, report).toBe(0);
    expect(sample.reads, report).toBeLessThanOrEqual(NOTCHES * READS_PER_NOTCH);
    await expect(page_.locator(".walkthrough-strip-stop").last()).toHaveClass(/is-current/);
    // A jump back to the top, as Home or a scrollbar drag makes, skips every stop's heading on the way.
    await page_.evaluate((element) => {
      element.closest(".editor-agent-view")!.scrollTop = 0;
    });
    await expect(page_.locator(".walkthrough-strip-stop").first()).toHaveClass(/is-current/);
    await expect(page_.getByRole("button", { name: "Previous Stop" })).toBeDisabled();
  });
});

// Flaked 2026-11-29 07:08 UTC (https://github.com/Kapps/weavie/actions/runs/46235964261): the watcher's late "added"
// for fields.ts rebuilt the built block, detaching the fold band between toBeInViewport and its click. Fixed by
// rebuilding a block only when a change switches it between the live file and its recorded copy.
test("an empty line still has a fold's row under it and can end a question's selection", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "walkthrough-empty-fold");
  const worktree = sessionWorktrees(weavie.workspace)[0]!;
  await writeFile(
    join(worktree, "fields.ts"),
    "class Fields {\n\n  a = 1;\n  b = 2;\n  c = 3;\n}\n",
  );
  const walkthrough = {
    ...published,
    stops: [
      {
        id: "fields",
        name: "Fields",
        title: "Fields",
        lead: "Read it.",
        code: [
          {
            path: "fields.ts",
            from: 1,
            to: 6,
            folds: [{ from: 3, to: 4, label: "two fields" }],
          },
        ],
      },
    ],
  };
  await submitAcpDraft(surface, `block:claude:publishWalkthrough:${JSON.stringify(walkthrough)}`);
  await surface
    .locator('[data-agent-walkthrough="claims"]')
    .getByRole("button", { name: "Open", exact: true })
    .click();
  const block = tab(page).locator(".walkthrough-code").first();
  const fold = block.locator(".code-band", { hasText: "2 lines · two fields" });
  await expect(fold).toBeInViewport();
  await expect(block.locator(".view-lines")).not.toContainText("a = 1");
  await clickPoint(page, fold);
  await expect(block.locator(".view-lines")).toContainText("a = 1");

  // A selection running onto the empty line is asked about from the last line with text.
  await block.locator(".view-line", { hasText: "class Fields" }).click();
  await page.keyboard.press("Home");
  await page.keyboard.press("Shift+ArrowDown");
  await page.keyboard.press("Shift+ArrowDown");
  await page.getByRole("button", { name: "Comment on Selection" }).click();
  await page.getByRole("textbox", { name: "Comment" }).fill("Why a class?");
  await page.getByRole("button", { name: "Send", exact: true }).click();
  await expect(block.locator("[data-walkthrough-question] .walkthrough-quote")).toHaveText(
    "class Fields {",
  );
});

test("a walkthrough's card stays collapsed once the host records the press, and expands at the next", async ({
  page,
  weavie,
}) => {
  const { surface, card } = await publish(page, weavie, "walkthrough-collapse");
  const toggle = card.locator(".agent-card-toggle");
  const stops = card.locator(".walkthrough-stop-row");
  await expect(stops.first()).toBeVisible();
  // A side question's reply follows the host's record of the press, and leaves the main transcript as it was.
  const recorded = async (text: string) => {
    await submitAcpDraft(surface, `/btw ${text}`);
    await expect(surface.getByText(`echo: ${text}`)).toBeVisible();
  };
  await toggle.click();
  await recorded("collapsed");
  await expect(toggle).toHaveAttribute("aria-expanded", "false");
  await expect(stops.first()).toBeHidden();
  await toggle.click();
  await recorded("expanded");
  await expect(toggle).toHaveAttribute("aria-expanded", "true");
  await expect(stops.first()).toBeVisible();
});

test("More lines shows twenty lines a side of a walkthrough's code block, and a question on one stays there", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "walkthrough-more-lines");
  const long = Array.from({ length: 60 }, (_, index) => `const v${index + 1} = ${index + 1};`);
  await writeFile(join(sessionWorktrees(weavie.workspace)[0]!, "long.ts"), long.join("\n"));
  const middle = {
    ...published,
    stops: [{ ...published.stops[1]!, code: [{ path: "long.ts", from: 30, to: 34 }] }],
  };
  await submitAcpDraft(surface, `block:claude:publishWalkthrough:${JSON.stringify(middle)}`);
  await surface.locator(".walkthrough-stop-row").click();
  const block = tab(page).locator(".walkthrough-code");
  const text = block.locator(".view-lines");
  const bands = block.locator(".code-band", { hasText: "More lines" });
  const shows = async (first: number, last: number) => {
    for (const line of [first, last]) await expect(text).toContainText(long[line - 1]!);
    for (const line of [first - 1, last + 1]) await expect(text).not.toContainText(long[line - 1]!);
  };

  await shows(30, 34);
  await clickPoint(page, bands.first());
  await shows(10, 34);
  await bands.last().evaluate((band) => band.scrollIntoView({ block: "center" }));
  await clickPoint(page, bands.last());
  await shows(10, 54);

  // A question about a loaded line is answered under that line.
  await block.locator(".view-line", { hasText: long[11]! }).click();
  await page.keyboard.press("Home");
  await page.keyboard.press("Shift+End");
  await page.getByRole("button", { name: "Comment on Selection" }).click();
  await page.getByRole("textbox", { name: "Comment" }).fill("Why twelve?");
  await page.getByRole("button", { name: "Send", exact: true }).click();
  const question = block.locator("[data-walkthrough-question]");
  await expect(question.locator(".walkthrough-quote")).toHaveText(long[11]!);
  await expect(question).toContainText("echo: Why twelve?");
});
