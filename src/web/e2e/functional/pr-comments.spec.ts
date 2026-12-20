import { appendFile, readFile, writeFile } from "node:fs/promises";
import { dirname, join } from "node:path";
import type { Page } from "@playwright/test";
import { clickIntoEditor, pressLineEnd, runCommand } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { prCard as card, openCommentedFile } from "../harness/pull-request";
import { jumpToReviewFile, openPullRequest } from "../harness/review";

// Inline PR review threads: cards in a layer beside Monaco (not view-zone DOM), sized to the visible code,
// with keyboard reply / new comment / edit round-tripping through the stubbed comment store.
test.use({ prScenario: true });

// Puts the caret on `line` of the focused editor.
async function goToLine(page: Page, line: number): Promise<void> {
  await clickIntoEditor(page);
  await page.keyboard.press("ControlOrMeta+Home");
  for (let i = 1; i < line; i++) await page.keyboard.press("ArrowDown");
}

test("a thread fits the visible editor and reserves its own space below its line", async ({
  page,
}) => {
  await openCommentedFile(page);
  const thread = card(page, "Why change this greeting?");
  const editor = await page.locator(".monaco-editor").first().boundingBox();
  const box = await thread.boundingBox();
  expect(editor).not.toBeNull();
  expect(box).not.toBeNull();
  if (editor && box) {
    expect(box.x).toBeGreaterThan(editor.x);
    expect(box.x + box.width).toBeLessThanOrEqual(editor.x + editor.width);
  }
  // The forge's profile photo renders; the viewer (no photo) gets a monogram.
  await expect(thread.locator("img.weavie-pr-avatar")).toHaveJSProperty("complete", true);
  expect(
    await thread
      .locator("img.weavie-pr-avatar")
      .evaluate((img: HTMLImageElement) => img.naturalWidth),
  ).toBeGreaterThan(0);
  await expect(thread.locator(".weavie-pr-card-foot span.weavie-pr-avatar")).toHaveText("Y");
  // The card sits below line 2 — the code after it is pushed down, never painted over.
  const below = page.locator(".monaco-editor .view-line", { hasText: "const message" }).first();
  await expect
    .poll(async () => {
      const card = await thread.boundingBox();
      return ((await below.boundingBox())?.y ?? 0) - ((card?.y ?? 0) + (card?.height ?? 0));
    })
    .toBeGreaterThanOrEqual(0);
});

test("reply from the keyboard: the card grows and the reply renders", async ({ page }) => {
  await openCommentedFile(page);
  const thread = card(page, "Why change this greeting?");
  const before = (await thread.boundingBox())?.height ?? 0;
  await thread.locator(".weavie-pr-reply-stub").click();
  const input = thread.locator(".weavie-pr-composer-input");
  await expect(input).toBeFocused();
  await input.fill("Addressed in the latest push.");
  await input.press("ControlOrMeta+Enter");
  await expect(
    thread.locator(".weavie-pr-comment-body", { hasText: "Addressed in the latest push." }),
  ).toBeVisible({ timeout: 10_000 });
  await expect(thread.locator(".weavie-pr-composer-input")).toHaveCount(0);
  // The review's hunk is untouched: Ctrl+Enter submitted the comment instead of Keeping the change.
  await expect(page.locator(".weavie-inline-added").first()).toBeVisible();
  expect((await thread.boundingBox())?.height ?? 0).toBeGreaterThan(before);
});

test("a new comment on a PR line posts, then its author can edit it", async ({ page }) => {
  await openCommentedFile(page);
  await goToLine(page, 5);
  await runCommand(page, "Comment on Line (Pull Request)");
  const draft = page.locator(".weavie-pr-card-draft");
  const input = draft.locator(".weavie-pr-composer-input");
  await expect(input).toBeFocused();
  await input.fill("Nit: keep the period.");
  await input.press("ControlOrMeta+Enter");
  const posted = card(page, "Nit: keep the period.");
  await expect(posted).toBeVisible({ timeout: 10_000 });
  await expect(draft).toHaveCount(0);

  await posted.locator(".weavie-pr-comment").hover();
  await posted.getByRole("button", { name: "Edit comment" }).click();
  // Editing swaps the body for the composer, so the card is found by its (only) open comment box.
  const edit = page.locator(".weavie-pr-card .weavie-pr-composer-input");
  await expect(edit).toHaveValue("Nit: keep the period.");
  await edit.fill("Nit: keep the trailing period.");
  await edit.press("ControlOrMeta+Enter");
  await expect(card(page, "Nit: keep the trailing period.")).toBeVisible({ timeout: 10_000 });
  // Someone else's comment offers no edit.
  await expect(
    card(page, "Why change this greeting?").getByRole("button", { name: "Edit comment" }),
  ).toHaveCount(0);
});

test("Escape cancels a new comment without touching the review", async ({ page }) => {
  await openCommentedFile(page);
  await goToLine(page, 5);
  await runCommand(page, "Comment on Line (Pull Request)");
  const input = page.locator(".weavie-pr-card .weavie-pr-composer-input");
  await expect(input).toBeFocused();
  await input.press("Escape");
  await expect(page.locator(".weavie-pr-card-draft")).toHaveCount(0);
  await expect(page.locator(".weavie-inline-toolbar")).toBeVisible();
});

test("threads show in the plain editor once the review is closed", async ({ page }) => {
  await openCommentedFile(page);
  await runCommand(page, "Close Diff");
  await expect(page.locator(".weavie-inline-toolbar")).toHaveCount(0, { timeout: 10_000 });
  await expect(card(page, "Why change this greeting?")).toBeVisible();
});

test("typing a long comment keeps every card on its line", async ({ page }) => {
  await openCommentedFile(page);
  await goToLine(page, 5);
  await runCommand(page, "Comment on Line (Pull Request)");
  const input = page.locator(".weavie-pr-card-draft .weavie-pr-composer-input");
  await expect(input).toBeFocused();
  for (let i = 0; i < 8; i++) await input.press(i === 0 ? "a" : "Shift+Enter");
  await input.press("Tab");
  await input.press("Shift+Tab");
  // Nothing inside the card layer scrolled; the draft still sits under line 5, the thread under line 2.
  expect(
    await page
      .locator(".weavie-zone-cards-clip")
      .first()
      .evaluate((el) => el.scrollTop),
  ).toBe(0);
  const line5 = page.locator(".monaco-editor .view-line", { hasText: 'greet("pull request")' });
  const draftTop = (await page.locator(".weavie-pr-card-draft").boundingBox())?.y ?? 0;
  const line5Box = await line5.boundingBox();
  expect(draftTop).toBeGreaterThanOrEqual((line5Box?.y ?? 0) + (line5Box?.height ?? 0) - 1);
});

test("Escape keeps the draft, and the comment command reopens it", async ({ page }) => {
  await openCommentedFile(page);
  const thread = card(page, "Why change this greeting?");
  await thread.locator(".weavie-pr-reply-stub").click();
  const input = thread.locator(".weavie-pr-composer-input");
  await input.fill("Half-written thought");
  await expect(thread.locator(".weavie-pr-button.ui-button-primary")).toBeEnabled();
  await input.press("Escape");
  await expect(input).toHaveCount(0);
  await thread.locator(".weavie-pr-reply-stub").click();
  await expect(thread.locator(".weavie-pr-composer-input")).toHaveValue("Half-written thought");
  await thread.locator(".weavie-pr-composer-input").fill("   ");
  await expect(thread.locator(".weavie-pr-button.ui-button-primary")).toBeDisabled();
});

test("stepping to a collapsed thread expands it, as the comment command does", async ({ page }) => {
  await openCommentedFile(page);
  const thread = card(page, "Why change this greeting?");
  const collapse = async () => {
    await thread.hover();
    await thread.getByRole("button", { name: "Collapse thread" }).click();
    await expect(thread.locator(".weavie-pr-summary")).toBeVisible();
  };
  await collapse();

  await goToLine(page, 6);
  await page.keyboard.press("ControlOrMeta+Alt+BracketLeft");
  await expect(page.locator(".pane-footer .footer-seg", { hasText: "Ln " })).toContainText("Ln 2,");
  await expect(thread).toHaveClass(/weavie-pr-card-current/);
  await expect(thread.locator(".weavie-pr-summary")).toHaveCount(0);

  await collapse();
  await runCommand(page, "Comment on Line (Pull Request)");
  await expect(page.locator(".weavie-pr-summary")).toHaveCount(0);
  await expect(thread.locator(".weavie-pr-composer-input")).toBeFocused();
});

test("commenting on a thread's line while threads are hidden shows them and replies to that thread", async ({
  page,
}) => {
  await openCommentedFile(page);
  const thread = card(page, "Why change this greeting?");
  await runCommand(page, "Toggle Pull Request Comments");
  await expect(thread).toHaveCount(0);

  await goToLine(page, 2);
  await runCommand(page, "Comment on Line (Pull Request)");
  await expect(thread.locator(".weavie-pr-composer-input")).toBeFocused();
  await expect(page.locator(".weavie-pr-card-draft")).toHaveCount(0);
});

test("the gutter + opens a hovered line's comment box, never for a deleted row, and the shortcut does too", async ({
  page,
}) => {
  await openCommentedFile(page);
  const add = page.locator(".weavie-pr-comment-add");
  // A deleted row reports the line below it, which the + must not claim. The zone sits under Monaco's line
  // layer, so the pointer goes to its box rather than the element.
  const removed = await page.locator(".weavie-inline-removed").first().boundingBox();
  await page.mouse.move((removed?.x ?? 0) + 40, (removed?.y ?? 0) + (removed?.height ?? 0) / 2);
  await expect(add).toHaveCount(0);
  await page.locator(".monaco-editor .view-line", { hasText: 'greet("pull request")' }).hover();
  await expect(add).toHaveCount(1);
  await add.hover();
  await expect(page.locator(".monaco-hover:visible")).toContainText(
    /Comment on Line \(Pull Request\) \(.+\)/,
  );
  await add.click();
  const input = page.locator(".weavie-pr-card-draft .weavie-pr-composer-input");
  await expect(input).toBeFocused();
  await input.press("Escape");
  await expect(input).toHaveCount(0);

  await goToLine(page, 5);
  await page.keyboard.press("ControlOrMeta+Alt+KeyC");
  await expect(input).toBeFocused();
});

test.describe("PR line questions", () => {
  test.use({
    workspaceSeed: {
      async run(workspace, { env }) {
        env.WEAVIE_AGENT_DEFAULTPROVIDER = "fake-acp";
        // The fake's session counter must not insert a file above the hovered PR line.
        await appendFile(join(workspace, ".git", "info", "exclude"), "\n/fake-session-sequence\n");
      },
    },
  });

  test("a code click asks about the whole line and the gutter still comments directly", async ({
    page,
    weavie,
  }) => {
    await openCommentedFile(page);
    await page
      .locator(".view-line", { hasText: "export function greet" })
      .click({ position: { x: 6, y: 6 } });
    await runCommand(page, "Ask Agent About Line");
    const cursorQuestion = page
      .getByRole("dialog", { name: "Ask agent about line 1" })
      .getByRole("textbox");
    await expect(cursorQuestion).toBeFocused();
    await cursorQuestion.press("Escape");
    const line = 'const message = greet("pull request");';
    const code = page.locator(".monaco-editor .view-line", { hasText: line });
    const ask = page.getByRole("button", { name: "Ask agent about line 5" });
    const clickLine = () => code.click({ position: { x: 81, y: 9 } });
    await clickLine();
    await expect(ask).toBeVisible();
    await writeFile(
      join(weavie.home, ".weavie", "keybindings.json"),
      JSON.stringify([{ key: "f9", command: "weavie.agent.askAboutLine" }]),
    );
    await expect(ask).toHaveAttribute("title", "Ask agent about line 5 (F9)");
    expect(await page.evaluate(() => window.__WEAVIE_EDITOR__?.getSelection()?.isEmpty())).toBe(
      true,
    );
    await ask.click();
    const dialog = page.getByRole("dialog", { name: "Ask agent about line 5" });
    const field = dialog.getByRole("textbox", { name: "Question for the agent" });
    const editorFocused = () => page.evaluate(() => window.__WEAVIE_EDITOR__?.hasTextFocus());
    await expect(dialog.getByText("Ask agent about line 5")).toBeVisible();
    await expect(field).toHaveAttribute("placeholder", "Question for the agent");
    await field.press("Escape");
    await expect.poll(editorFocused).toBe(true);
    await clickLine();
    await ask.click();
    await dialog.getByRole("button", { name: "Cancel" }).click();
    await expect.poll(editorFocused).toBe(true);
    await clickLine();
    await ask.click();
    const question = "Where does this greeting go?";
    await field.fill(question);
    await dialog.getByRole("button", { name: "Send", exact: true }).click();
    await expect.poll(editorFocused).toBe(true);
    const answer = page.locator("[data-inline-reply] .agent-markdown");
    await expect(answer).toContainText(question);
    const log = await readFile(
      join(weavie.home, ".weavie", "fake-acp-state", "wire-prompts.jsonl"),
      "utf8",
    );
    const { parameters } = JSON.parse(log.trimEnd().split("\n").at(-1)!);
    expect(parameters.prompt).toContainEqual(
      expect.objectContaining({
        type: "text",
        text: expect.stringContaining(`hello.ts:5:1-5:${line.length + 1}\n${line}`),
      }),
    );
    await expect(card(page, question)).toHaveCount(0);

    await code.hover();
    await page.locator(".weavie-pr-comment-add").click();
    await expect(page.getByRole("toolbar", { name: "Selection actions" })).toHaveCount(0);
    await expect(page.getByPlaceholder("Comment on PR #101, line 5…")).toBeFocused();
    await page.keyboard.press("Escape");
  });

  test("only a plain click on live, nonblank code opens line actions", async ({ page }) => {
    await openCommentedFile(page);
    const toolbar = page.getByRole("toolbar", { name: "Selection actions" });
    const code = page.locator(".view-line", { hasText: 'greet("pull request")' });
    const click = { position: { x: 86, y: 8 } };
    await code.click(click);
    await expect(toolbar).toBeVisible();
    await page.keyboard.press("ArrowDown");
    await expect(toolbar).toHaveCount(0);
    await page.keyboard.press("ArrowUp");
    await expect(toolbar).toHaveCount(0);

    // From the editor, not a line's node: Monaco replaces that node whenever it re-renders the line.
    const { x, y } = await page.evaluate(() => {
      const editor = window.__WEAVIE_EDITOR__!;
      const rect = editor.getDomNode()!.getBoundingClientRect();
      const at = editor.getScrolledVisiblePosition({ lineNumber: 4, column: 1 })!;
      return { x: rect.left + at.left + 16, y: rect.top + at.top + at.height / 2 };
    });
    const clickBlank = () => page.mouse.click(x, y);
    await clickBlank();
    await expect(toolbar).toHaveCount(0);
    await runCommand(page, "Ask Agent About Line");
    await expect(page.getByText("Move to a nonblank line to ask the agent.")).toBeVisible();
    await expect(toolbar).toHaveCount(0);
    await clickBlank();
    await page.keyboard.type("   ");
    await clickBlank();
    await expect(toolbar).toHaveCount(0);
    const removed = (await page.locator(".weavie-inline-removed").last().boundingBox())!;
    await page.mouse.click(x, removed.y + removed.height / 2);
    await expect(toolbar).toHaveCount(0);
    await code.click({ ...click, button: "right" });
    await expect(toolbar).toHaveCount(0);
    await page.keyboard.press("Escape");

    await code.dblclick(click);
    await expect(toolbar.getByRole("button", { name: "Comment on Selection" })).toBeVisible();
    await page.keyboard.press("ArrowRight");
    await code.click(click);
    await expect(toolbar.getByRole("button", { name: "Ask agent about line 5" })).toBeVisible();
    await page.keyboard.type("X");
    await expect(code).toContainText("X");
    await expect(toolbar).toHaveCount(0);
    await runCommand(page, "Close Diff");
    await expect(page.locator(".weavie-inline-toolbar")).toHaveCount(0);
    await code.click(click);
    await expect(toolbar).toHaveCount(0);
  });

  test("a parked review of another file leaves clicks in a plain PR file alone", async ({
    page,
  }) => {
    await openCommentedFile(page);
    await runCommand(page, "Close Diff");
    await expect(page.locator(".weavie-inline-toolbar")).toHaveCount(0);
    const file = await page.locator(".editor").getAttribute("data-active-file");
    await appendFile(join(dirname(file!), "notes.txt"), "A local change\n");
    await runCommand(page, "Diff Against HEAD");
    await expect(page.locator(".unified-review-tree-row", { hasText: "notes.txt" })).toBeVisible();
    await page.locator(".editor-tab", { hasText: "hello.ts" }).click();
    await expect(page.locator(".weavie-inline-stack-name")).toHaveText("Review changes");
    await expect(page.locator(".weavie-inline-stack-sub")).toContainText("vs HEAD");
    await expect(card(page, "Why change this greeting?")).toBeVisible();
    await expect(page.locator(".weavie-inline-added")).toHaveCount(0);
    await page.locator(".view-line", { hasText: 'greet("pull request")' }).click();
    await expect(page.getByRole("toolbar", { name: "Selection actions" })).toHaveCount(0);
  });

  test("a review line number opens the file and a code click can attach the line", async ({
    page,
  }) => {
    await openPullRequest(page);
    await jumpToReviewFile(page, "hello.ts");
    const section = page.locator(".unified-review-file", {
      has: page.locator(".unified-review-file-name", { hasText: "hello.ts" }),
    });
    await section.locator(".line-numbers", { hasText: /^5$/ }).click();
    await expect(page.locator(".unified-review")).toHaveCount(0);
    await expect
      .poll(() => page.evaluate(() => window.__WEAVIE_EDITOR__?.getPosition()?.lineNumber))
      .toBe(5);
    await expect(page.getByRole("toolbar", { name: "Selection actions" })).toHaveCount(0);
    const line = 'const message = greet("pull request");';
    await page.locator(".view-line", { hasText: line }).click({ position: { x: 66, y: 8 } });
    await page.getByRole("button", { name: "Attach line 5 to prompt" }).click();
    await expect(page.locator("[data-agent-composer] .agent-attachment-selection")).toContainText(
      `hello.ts:5:1-5:${line.length + 1}`,
    );
  });

  test("a unified review question can quote a local edit that GitHub cannot anchor", async ({
    page,
  }) => {
    await openPullRequest(page);
    await jumpToReviewFile(page, "feature.ts");
    const section = page.locator(".unified-review-file", {
      has: page.locator(".unified-review-file-name", { hasText: "feature.ts" }),
    });
    const line = section.locator(".view-line", { hasText: "export const feature" });
    const code = { position: { x: 10, y: 8 } };
    await line.click(code);
    await pressLineEnd(page);
    // Hold back the thread's extra row so it always grows after the toolbar opens.
    const hold = await page.addStyleTag({
      content: ".weavie-pr-context { display: none !important }",
    });
    await page.keyboard.type(" // local");
    await expect(line).toContainText("// local");
    await line.click(code);
    const ask = page.getByRole("button", { name: "Ask agent about line 1" });
    await expect(ask).toBeVisible();
    const height = () => section.locator(".monaco-editor").evaluate((node) => node.clientHeight);
    const before = await height();
    await hold.evaluate((style) => style.remove());
    await expect.poll(height).toBeGreaterThan(before);
    await expect(section.locator(".weavie-pr-comment-add")).toHaveCount(0);
    await expect(ask).toBeVisible();
    await ask.click();
    const dialog = page.getByRole("dialog", { name: "Ask agent about line 1" });
    await dialog.getByRole("textbox").fill("Check this flag");
    await dialog.getByRole("button", { name: "Send", exact: true }).click();
    const answer = section.locator("[data-inline-reply] .agent-markdown");
    await expect(answer).toContainText("feature.ts:1:1-");
    await expect(answer).toContainText("export const feature = true; // local");
  });
});
