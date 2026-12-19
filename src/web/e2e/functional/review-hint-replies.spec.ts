import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Locator } from "@playwright/test";
import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { openFile, runCommand } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { hintPopover } from "../harness/review";

const command = "Comment on Review Hint";
const hint = {
  path: "notes.txt",
  line: 1,
  severity: "bug",
  text: "Missing title\nReaders need a heading.",
};

async function report(surface: Locator, text: string) {
  await submitAcpDraft(surface, `mcp:addReviewHint:${JSON.stringify({ ...hint, text })}`);
  await expect(surface.locator(".agent-entry-result").last()).toContainText(
    "Hint added at notes.txt:1.",
  );
}

test("a comment stays with the chosen hint through another hint on the line, dismissal and reload", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "reply-to-hint");
  await report(surface, "Missing date");
  await report(surface, hint.text);
  await openFile(page, hint.path);
  const pills = page.locator(".weavie-hint-pill");
  await expect(pills).toHaveCount(2);
  const popover = hintPopover(page);
  const bubble = popover.getByRole("button", { name: command });
  const dialog = page.getByRole("dialog", { name: command });
  const comment = dialog.getByRole("textbox");
  const cards = page.locator("[data-inline-reply]");
  const answer = cards.first().locator(".agent-markdown");
  await pills.filter({ hasText: "Missing title" }).hover();
  await expect(popover).toHaveCSS("border-radius", "0px");
  await bubble.click();
  await expect(bubble).toHaveAttribute("aria-expanded", "true");
  await expect(comment).toBeFocused();
  await expect(dialog.getByRole("button", { name: "Send" })).toBeDisabled();
  await comment.fill("Which heading?");
  await pills.filter({ hasText: "Missing date" }).hover();
  await expect(popover).toContainText("Missing title");
  await bubble.click();
  await expect(comment).toHaveValue("Which heading?");
  await runCommand(page, command);
  await expect(comment).toBeFocused();
  await expect(comment).toHaveValue("Which heading?");
  await comment.press("Enter");
  await expect(dialog).toHaveCount(0);
  await expect(popover).toHaveCount(0);
  await expect(answer).toContainText("echo: Which heading?");
  await expect(answer).toContainText("notes.txt:1");
  await expect(answer).toContainText("Readers need a heading.");
  await expect(answer).toContainText("just plain text");
  await expect(answer).not.toContainText("Missing date");

  await pills.filter({ hasText: "Missing title" }).click();
  await popover.getByRole("button", { name: "Dismiss hint" }).click();
  await expect(pills).toHaveCount(1);
  await pills.click();
  await bubble.click();
  await comment.fill("Which date?");
  await dialog.getByRole("button", { name: "Send" }).click();
  await expect(cards.nth(1).locator(".agent-markdown")).toContainText("Missing date");

  await page.reload();
  await openFile(page, hint.path);
  await expect(cards).toHaveCount(2);
  await cards.first().getByRole("button", { name: "Reply", exact: true }).click();
  await expect(cards.first().locator(".agent-attachment-selection")).toContainText("Missing title");
  const reply = cards.first().getByRole("textbox", { name: "Reply", exact: true });
  await reply.fill("What would you call it?");
  await reply.press("Enter");
  await expect(answer.last()).toContainText("echo: What would you call it?");
  await expect(answer.last()).toContainText("Readers need a heading.");
  await expect(answer.last()).not.toContainText("Missing date");
  await expect(
    surface.locator(".agent-markdown", { hasText: "echo: What would you call it?" }),
  ).toBeVisible();
});

test("an edit above a hint while typing moves both the question's location and the answer", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "moving-hint");
  await report(surface, hint.text);
  await openFile(page, hint.path);
  await page.locator(".weavie-hint-pill").click();
  await hintPopover(page).getByRole("button", { name: command }).click();
  const comment = page.getByRole("dialog", { name: command }).getByRole("textbox");
  await comment.fill("Where?");
  const file = join(sessionWorktrees(weavie.workspace)[0]!, hint.path);
  await writeFile(file, "a line above\njust plain text\n");
  const line = page.locator(".monaco-editor .view-line", { hasText: "just plain text" });
  await expect(
    page.locator(".monaco-editor .view-line", { hasText: "a line above" }),
  ).toBeVisible();
  await comment.press("Enter");
  const card = page.locator("[data-inline-reply]");
  await expect(card.locator(".agent-markdown")).toContainText("notes.txt:2");
  expect((await card.boundingBox())!.y).toBeGreaterThan((await line.boundingBox())!.y);
});

test("the cursor command can cancel, attach to a draft and send with inline replies disabled", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "hint-in-pane");
  await report(surface, hint.text);
  await submitAcpDraft(surface, 'mcp:setSetting:{"key":"editor.inlineReplies","value":false}');
  await expect(surface.locator(".agent-entry-result").last()).toContainText("setSetting:");
  const composer = surface.locator("[data-agent-composer]");
  await composer.locator("textarea").fill("Draft");
  await openFile(page, hint.path);
  await expect(page.locator(".weavie-hint-pill")).toBeVisible();
  await runCommand(page, command);
  const dialog = page.getByRole("dialog", { name: command });
  const comment = dialog.getByRole("textbox");
  await expect(comment).toBeFocused();
  await comment.fill("Discard");
  await comment.press("Escape");
  await expect(dialog).toHaveCount(0);
  await expect(page.locator(".editor-surface .monaco-editor.focused")).toHaveCount(1);
  await expect(hintPopover(page).getByRole("button", { name: command })).toHaveAttribute(
    "aria-expanded",
    "false",
  );
  await runCommand(page, command);
  await expect(comment).toHaveValue("");
  await comment.fill("Keep for later");
  await dialog.getByRole("button", { name: "Add to context" }).click();
  await expect(composer.locator("textarea")).toHaveValue("Draft");
  await expect(composer.locator(".agent-attachment-selection")).toContainText(
    "Missing title — Keep for later",
  );

  await page.locator(".weavie-hint-pill").click();
  await hintPopover(page).getByRole("button", { name: command }).click();
  await comment.fill("Why a heading?");
  await comment.press("Enter");
  await expect(
    surface.locator(".agent-markdown", { hasText: "echo: Why a heading?" }),
  ).toContainText("Readers need a heading.");
  await expect(page.locator("[data-inline-reply]")).toHaveCount(0);
  await expect(composer.locator("textarea")).toHaveValue("Draft");
  await expect(composer.locator(".agent-attachment-selection")).toHaveCount(1);
});

test.describe("terminal Claude", () => {
  test.use({ fakeScript: { steps: [{ op: "mcp", tool: "addReviewHint", args: hint }] } });

  test("Send submits the hint and question together, Add to context leaves the input editable", async ({
    page,
    weavie,
  }) => {
    await openFile(page, hint.path);
    const terminal = page.locator(
      '.terminal-surface[data-kind="terminal:claude"] .xterm-helper-textarea',
    );
    const dialog = page.getByRole("dialog", { name: command });
    const ask = async (question: string, action: string) => {
      await page.locator(".weavie-hint-pill").click();
      await hintPopover(page).getByRole("button", { name: command }).click();
      await dialog.getByRole("textbox").fill(question);
      await dialog.getByRole("button", { name: action }).click();
      await expect(terminal).toBeFocused();
    };
    await ask("Which heading?", "Send");
    await expect.poll(() => weavie.fakeLog()).toContain("input Which heading?\x1b[201~");
    expect(weavie.fakeLog()).toContain("input \x1b[200~Review hint #");
    expect(weavie.fakeLog()).toMatch(/Review hint #\d+ at .*notes\.txt:1$/m);
    expect(weavie.fakeLog()).toContain("input Readers need a heading.");
    expect(weavie.fakeLog()).toContain("input just plain text");
    await expect(page.locator("[data-inline-reply]")).toHaveCount(0);

    await ask("Try", "Add to context");
    await page.keyboard.type(" a title");
    await page.keyboard.press("Enter");
    await expect.poll(() => weavie.fakeLog()).toContain("input Try\x1b[201~ a title");
  });
});
