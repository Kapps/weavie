import { readFile } from "node:fs/promises";
import { join } from "node:path";
import type { Locator, Page } from "@playwright/test";
import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { clickIntoEditor, openFile } from "../harness/actions";
import { offCentre } from "../harness/alignment";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { drag, wordsBox } from "../harness/text-selection";

test("reply selections require an action and retain independent comments and excerpts", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "attach-selection");
  await submitAcpDraft(surface, "alpha bravo charlie");
  await submitAcpDraft(surface, "delta echo foxtrot");
  const first = surface.locator(".agent-markdown", { hasText: "echo: alpha bravo charlie" });
  const second = surface.locator(".agent-markdown", { hasText: "echo: delta echo foxtrot" });
  await expect(second).toBeVisible();
  const chips = surface.locator("[data-agent-composer] .agent-attachment-selection");

  await highlight(page, first);
  await expect(page.getByRole("toolbar", { name: "Selection actions" })).toBeVisible();
  await expect(chips).toHaveCount(0);
  const iconColors = await page
    .getByRole("toolbar", { name: "Selection actions" })
    .evaluate((toolbar) => {
      const foreground = getComputedStyle(document.querySelector(".app")!).color;
      return [...toolbar.querySelectorAll("svg")].map((icon) => ({
        foreground,
        stroke: getComputedStyle(icon).stroke,
        width: icon.getBoundingClientRect().width,
      }));
    });
  expect(iconColors).toHaveLength(2);
  for (const icon of iconColors) {
    expect(icon.stroke).toBe(icon.foreground);
    expect(icon.width).toBeGreaterThan(0);
  }
  await page.getByRole("button", { name: "Attach Selection to Prompt", exact: true }).click();
  await expect(chips).toHaveCount(1);
  expect(await offCentre(chips)).toEqual([]);

  await highlight(page, second);
  await page.getByRole("button", { name: "Comment on Selection", exact: true }).click();
  const dialog = page.getByRole("dialog", { name: "Comment on Selection" });
  await expect(page.locator(".modal-backdrop")).toHaveCount(0);
  await expect(dialog.getByRole("button", { name: "Add to context", exact: true })).toBeDisabled();
  await dialog.getByRole("textbox", { name: "Comment", exact: true }).fill("discard this note");
  await dialog.getByRole("button", { name: "Cancel", exact: true }).click();
  await expect(chips).toHaveCount(1);

  await highlight(page, second);
  await page.getByRole("button", { name: "Comment on Selection", exact: true }).click();
  await dialog
    .getByRole("textbox", { name: "Comment", exact: true })
    .fill("Explain the second phrase");
  await dialog.getByRole("button", { name: "Add to context", exact: true }).click();
  await expect(chips).toHaveCount(2);
  await expect(chips.nth(0)).toContainText("echo: alpha bravo charlie");
  await expect(chips.nth(1)).toContainText("Explain the second phrase");

  await highlight(page, first);
  await page.getByRole("button", { name: "Attach Selection to Prompt", exact: true }).click();
  await expect(chips).toHaveCount(3);
  await chips.nth(2).getByRole("button", { name: "Remove attachment" }).click();
  await expect(chips).toHaveCount(2);
  await expect(chips.nth(1)).toContainText("Explain the second phrase");
  await submitAcpDraft(surface, "answer both");
  await expect(chips).toHaveCount(0);
  const answer = surface.locator(".agent-markdown", { hasText: "echo: answer both" });
  await expect(answer).toContainText("Attached selection (echo: alpha bravo charlie):");
  await expect(answer).toContainText(
    "echo: delta echo foxtrot\n\nComment:\nExplain the second phrase",
  );
  await expect(answer).not.toContainText("discard this note");
});

test("a whole line, or a drag past the ends of its text, offers the reply's selection actions", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "attach-whole-line");
  await openFile(page, "notes.txt");
  await submitAcpDraft(surface, "alpha bravo charlie");
  await submitAcpDraft(surface, "delta echo foxtrot");
  const reply = surface.locator(".agent-markdown", { hasText: "echo: delta echo foxtrot" });
  await expect(reply).toBeVisible();
  // Completed replies replace their paragraphs once, so measure after the turn settles.
  await expect(page.locator(".agent-working")).toHaveCount(0);
  const toolbar = page.getByRole("toolbar", { name: "Selection actions" });
  const selected = () => page.evaluate(() => getSelection()!.toString().trim());
  const words = await wordsBox(reply.locator("p"));
  const box = (await reply.boundingBox())!;
  const pane = (await surface.boundingBox())!;
  const middle = words.y + words.height / 2;
  const line = "echo: delta echo foxtrot";
  const wholeLine = () =>
    drag(page, [box.x - 5, middle], [words.right + 20, box.y + box.height + 6]);
  const offered = async (highlight: () => Promise<void>, text: string) => {
    await page.evaluate(() => getSelection()!.removeAllRanges());
    await highlight();
    await expect(toolbar).toBeVisible();
    expect(await selected()).toBe(text);
    await page.keyboard.press("Escape");
    await expect(toolbar).toHaveCount(0);
  };

  await offered(() => page.mouse.click(words.x + 20, middle, { clickCount: 3 }), line);
  await offered(wholeLine, line);
  // Released over the editor: the highlight stays on the line instead of running into the other pane.
  await offered(() => drag(page, [words.x, middle], [pane.x + pane.width + 200, middle]), line);
  await offered(() => drag(page, [words.right, middle], [box.x - 5, middle]), line);
  await offered(() => drag(page, [words.right, middle], [words.x, box.y - 3]), line);

  // A click that drops the highlight leaves nothing to act on.
  await page.mouse.click(words.x + 20, middle);
  expect(await selected()).toBe("");
  await expect(toolbar).toHaveCount(0);

  // A highlight that takes in another entry's text belongs to neither.
  await drag(page, [words.right, middle], [words.x, box.y - 60]);
  expect(await selected()).toContain("delta echo foxtrot\n");
  await expect(toolbar).toHaveCount(0);

  // Inline code is picked on its own, while the words around it still take the whole line.
  await submitAcpDraft(surface, "run `tool build --all` before `start`");
  const coded = surface.locator(".agent-markdown", { hasText: "echo: run tool build" });
  await expect(coded.locator("code")).toHaveCount(2);
  await expect(page.locator(".agent-working")).toHaveCount(0);
  const code = coded.locator("code");
  await offered(() => code.first().click({ clickCount: 3 }), "tool build --all");
  await offered(() => code.last().click({ clickCount: 3 }), "start");
  const sentence = await wordsBox(coded.locator("p"));
  await offered(
    () => page.mouse.click(sentence.x + 10, sentence.y + sentence.height / 2, { clickCount: 3 }),
    "echo: run tool build --all before start",
  );
});

test("the palette retains a reply selection until the user moves elsewhere", async ({ page }) => {
  const surface = await createAcpSession(page, "attach-selection-command");
  await submitAcpDraft(surface, "delta echo foxtrot");
  const reply = surface.locator(".agent-markdown", { hasText: "echo: delta echo foxtrot" });
  await expect(reply).toBeVisible();
  await highlight(page, reply);
  await page.keyboard.press("ControlOrMeta+Shift+p");
  await page.locator(".tb-omnibar-input").fill(">Attach Selection to Prompt");
  await page
    .locator(".tb-omnibar-row")
    .filter({
      has: page.locator(".tb-row-leaf", { hasText: /^Attach Selection to Prompt$/ }),
    })
    .click();
  const chips = surface.locator("[data-agent-composer] .agent-attachment-selection");
  await expect(chips).toHaveCount(1);
  await expect(chips).toContainText("echo: delta echo foxtrot");

  await highlight(page, reply);
  await surface.locator("[data-agent-composer] textarea").click();
  await page.locator(".tb-omnibar-input").click();
  await page.locator(".tb-omnibar-input").fill(">Attach Selection to Prompt");
  await expect(
    page.locator(".tb-omnibar-row").filter({
      has: page.locator(".tb-row-leaf", { hasText: /^Attach Selection to Prompt$/ }),
    }),
  ).toHaveCount(0);
});

test("editor selections retain automatic context and can pin excerpts with source comments", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "editor-selection-context");
  await openFile(page, "notes.txt");
  await clickIntoEditor(page);
  await page.keyboard.press("ControlOrMeta+a");
  const chips = surface.locator("[data-agent-composer] .agent-attachment-selection");
  await expect(page.getByRole("toolbar", { name: "Selection actions" })).toBeVisible();
  await expect(chips).toHaveCount(0);
  await submitAcpDraft(surface, "automatic context");
  await expect(
    surface.locator(".agent-markdown", { hasText: "echo: automatic context" }),
  ).toBeVisible();
  const transcript = join(weavie.home, ".weavie", "fake-acp-state", "wire-prompts.jsonl");
  const prompts = (await readFile(transcript, "utf8"))
    .trim()
    .split("\n")
    .map((line) => JSON.parse(line));
  const context = prompts
    .at(-1)
    .parameters.prompt.find((block: { resource?: { uri: string } }) =>
      block.resource?.uri.includes("#selection"),
    );
  expect(context.resource.text).toContain("just plain text");

  await clickIntoEditor(page);
  await page.keyboard.press("Home");
  await page.keyboard.press("Shift+End");
  await page.getByRole("button", { name: "Attach Selection to Prompt", exact: true }).click();
  await expect(chips).toHaveCount(1);
  await expect(chips).toContainText("notes.txt:1:1-1:16");
  await clickIntoEditor(page);
  await page.keyboard.press("Home");
  await page.keyboard.press("Shift+End");
  await page.getByRole("button", { name: "Comment on Selection", exact: true }).click();
  const dialog = page.getByRole("dialog", { name: "Comment on Selection" });
  await dialog
    .getByRole("textbox", { name: "Comment", exact: true })
    .fill("Rewrite this specification line");
  await dialog.getByRole("button", { name: "Add to context", exact: true }).click();
  await expect(chips).toHaveCount(2);
  await clickIntoEditor(page);
  await page.keyboard.press("Home");
  await page.keyboard.press("Shift+End");
  await expect(page.getByRole("toolbar", { name: "Selection actions" })).toBeVisible();
  await page.keyboard.press("ArrowRight");
  await expect(page.getByRole("toolbar", { name: "Selection actions" })).toHaveCount(0);
  await expect(chips).toHaveCount(2);
  await submitAcpDraft(surface, "apply the note");
  const answer = surface.locator(".agent-markdown", { hasText: "echo: apply the note" });
  await expect(answer).toContainText("notes.txt:1:1-1:16");
  await expect(answer).toContainText(
    "just plain text\n\nComment:\nRewrite this specification line",
  );
  await expect(chips).toHaveCount(0);
});

test("a selection comment sends on Enter and joins the next prompt on Mod+Enter", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "selection-comment-keys");
  await openFile(page, "notes.txt");
  const draft = surface.locator("[data-agent-composer] textarea");
  await draft.fill("unsent draft");
  const chips = surface.locator("[data-agent-composer] .agent-attachment-selection");
  const dialog = page.getByRole("dialog", { name: "Comment on Selection" });
  const comment = dialog.getByRole("textbox", { name: "Comment", exact: true });
  const commentOnLine = async (): Promise<void> => {
    await clickIntoEditor(page);
    await page.keyboard.press("Home");
    await page.keyboard.press("Shift+End");
    await page.getByRole("button", { name: "Comment on Selection", exact: true }).click();
    await expect(comment).toBeFocused();
  };

  await commentOnLine();
  await expect(dialog.getByRole("button", { name: "Send", exact: true })).toHaveAttribute(
    "title",
    "Send (Enter)",
  );
  await expect(dialog.getByRole("button", { name: "Add to context", exact: true })).toHaveAttribute(
    "title",
    /^Add to context \((Ctrl|⌘)\+Enter\)$/,
  );
  await page.keyboard.press("Enter");
  await expect(comment).toHaveValue("");
  await page.keyboard.type("why this line");
  await page.keyboard.press("Shift+Enter");
  await page.keyboard.type("and not another");
  await expect(comment).toHaveValue("why this line\nand not another");
  await page.keyboard.press("Enter");
  await expect(dialog).toHaveCount(0);
  const answer = surface.locator(".agent-markdown", { hasText: "echo: why this line" });
  await expect(answer).toContainText("and not another");
  await expect(answer).toContainText("Attached selection (notes.txt:1:1-1:16):");
  await expect(answer).toContainText("just plain text");
  await expect(answer).not.toContainText("Comment:");
  await expect(draft).toHaveValue("unsent draft");
  await expect(chips).toHaveCount(0);

  await commentOnLine();
  await page.keyboard.type("collect this");
  await page.keyboard.press("ControlOrMeta+Enter");
  await expect(dialog).toHaveCount(0);
  await expect(chips).toHaveCount(1);
  await expect(chips).toContainText("collect this");
  await expect(draft).toHaveValue("unsent draft");
  await expect(surface.locator(".agent-markdown", { hasText: "collect this" })).toHaveCount(0);
});

test("review chords pressed in a selection comment leave the pending change alone", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "selection-comment-review");
  const worktree = sessionWorktrees(weavie.workspace).find((path) =>
    path.endsWith("selection-comment-review"),
  )!;
  const file = join(worktree, "notes.txt");
  await submitAcpDraft(surface, `fs:${file}`);
  await expect(surface).toContainText("fs: written through ACP");
  await openFile(page, "notes.txt");
  const pending = page.locator(".weavie-inline-added");
  await expect(pending).toHaveCount(1);

  await clickIntoEditor(page);
  await page.keyboard.press("Home");
  await page.keyboard.press("Shift+End");
  await page.getByRole("button", { name: "Comment on Selection", exact: true }).click();
  const dialog = page.getByRole("dialog", { name: "Comment on Selection" });
  const comment = dialog.getByRole("textbox", { name: "Comment", exact: true });
  await expect(comment).toBeFocused();
  await page.keyboard.type("keep typing");
  await page.keyboard.press("ControlOrMeta+Backspace");
  await expect(comment).not.toHaveValue("keep typing");
  await page.keyboard.type("note");
  await dialog.getByRole("button", { name: "Cancel", exact: true }).focus();
  await page.keyboard.press("ControlOrMeta+Enter");
  await expect(dialog).toBeVisible();
  await comment.focus();
  await page.keyboard.press("ControlOrMeta+Enter");
  await expect(surface.locator("[data-agent-composer] .agent-attachment-selection")).toContainText(
    "note",
  );
  await expect(pending).toHaveCount(1);
  await expect(page.locator(".weavie-inline-accepted")).toHaveCount(0);
  expect(await readFile(file, "utf8")).toBe("written through ACP");
});

async function highlight(page: Page, reply: Locator): Promise<void> {
  // Completed replies replace their paragraphs once, so measure after the turn settles.
  await expect(page.locator(".agent-working")).toHaveCount(0);
  await reply.scrollIntoViewIfNeeded();
  const box = (await reply.locator("p").first().boundingBox())!;
  const middle = box.y + box.height / 2;
  await drag(page, [box.x + 1, middle], [box.x + box.width - 1, middle]);
}
