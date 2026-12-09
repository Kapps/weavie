import { readFile } from "node:fs/promises";
import { join } from "node:path";
import {
  activeSessionSlot,
  clickIntoEditor,
  createSession,
  openFile,
  pressDocumentEnd,
  pressDocumentStart,
  runCommand,
  showParked,
  typeInEditor,
} from "../harness/actions";
import { expect, test } from "../harness/fixtures";

// Text-editing journeys beyond the open→save→persist path in editor.spec.ts: Monaco-native undo/redo isn't
// hijacked by Weavie's diff keybindings, per-tab buffers stay isolated across a tab switch, and an unsaved
// scratch buffer guards its close. Pure frontend (Monaco + tab store), so headless-only.

test("undo and redo work in the editor and aren't hijacked by diff keybindings", async ({
  page,
}) => {
  await openFile(page, "hello.ts");
  const viewLines = page.locator(".monaco-editor .view-lines");

  await viewLines.first().click();
  await pressDocumentStart(page);
  // A contiguous token is a single Monaco undo unit, so one undo removes exactly it.
  await page.keyboard.type("UNDOMARKER");
  await expect(viewLines).toContainText("UNDOMARKER");

  await page.keyboard.press("ControlOrMeta+z");
  await expect(viewLines).not.toContainText("UNDOMARKER");

  // Redo is platform-specific in Monaco: Ctrl+Y on Windows/Linux, Cmd+Shift+Z on macOS (Cmd+Y is not redo).
  await page.keyboard.press(process.platform === "darwin" ? "Meta+Shift+z" : "Control+y");
  await expect(viewLines).toContainText("UNDOMARKER");
});

test("edits in two tabs stay isolated across a tab switch", async ({ page }) => {
  await openFile(page, "hello.ts");
  await clickIntoEditor(page);
  await pressDocumentStart(page);
  await typeInEditor(page, "HELLOEDIT");

  await openFile(page, "notes.txt");
  await clickIntoEditor(page);
  await pressDocumentStart(page);
  await typeInEditor(page, "NOTESEDIT");
  await expect(page.locator(".monaco-editor .view-lines")).toContainText("NOTESEDIT");

  // Back to hello.ts: its buffer kept its own edit and never picked up notes.txt's.
  await page.locator(".editor-tab", { hasText: "hello.ts" }).click();
  const viewLines = page.locator(".monaco-editor .view-lines");
  await expect(viewLines).toContainText("HELLOEDIT");
  await expect(viewLines).not.toContainText("NOTESEDIT");
});

test("closing an unsaved scratch buffer prompts before discarding", async ({ page }) => {
  await runCommand(page, "New File");
  const tab = page.locator(".editor-tab").last();
  await expect(tab).toBeVisible();

  await clickIntoEditor(page);
  await typeInEditor(page, "SCRATCHEDIT");

  await tab.hover();
  await tab.locator(".editor-tab-close").click();

  // A dirty scratch (no autosave target) guards its close; confirming discards it.
  const dialog = page.locator(".confirm-dialog");
  await expect(dialog).toBeVisible();
  await dialog.locator(".confirm-btn-primary").click();
  await expect(page.locator(".editor-tab")).toHaveCount(0);
});

test("saving a scratch file replaces its tab and subsequent edits save to the named file", async ({
  page,
  weavie,
}) => {
  await runCommand(page, "New File");
  const scratchPath = await page.locator(".editor-tab.active").getAttribute("title");
  if (scratchPath === null) throw new Error("Scratch tab has no path");
  await clickIntoEditor(page);
  await typeInEditor(page, "scratch content");
  await page.keyboard.press("ControlOrMeta+s");
  const prompt = page.locator(".session-prompt-input");
  await expect(prompt).toBeFocused();
  await prompt.fill("saved-scratch.txt");
  await prompt.press("Enter");
  await expect(prompt).toHaveCount(0);
  await expect(page.locator(".editor-tab")).toHaveCount(1);
  await expect(page.locator(".editor-tab.active")).toHaveAttribute(
    "title",
    join(weavie.workspace, "saved-scratch.txt"),
  );
  await expect
    .poll(() => readFile(join(weavie.workspace, "saved-scratch.txt"), "utf8"))
    .toBe("scratch content");
  await clickIntoEditor(page);
  await pressDocumentEnd(page);
  await typeInEditor(page, " plus a later edit");
  await expect
    .poll(() => readFile(join(weavie.workspace, "saved-scratch.txt"), "utf8"))
    .toBe("scratch content plus a later edit");
  await expect(readFile(scratchPath, "utf8")).rejects.toMatchObject({ code: "ENOENT" });
});

test("an emptied scratch closed before its save leaves nothing to save when the session reopens", async ({
  page,
}) => {
  // A worktree session, so it can be unloaded and reopened.
  await createSession(page, { branch: "e2e/emptied-scratch", provider: "claude" });
  await page.locator(".editor-empty-action", { hasText: "New File" }).click();
  await expect(page.locator(".editor-tab")).toHaveCount(1);
  await clickIntoEditor(page);
  await typeInEditor(page, "SCRATCHEDIT");
  // Erase and close inside the autosave debounce, so the emptied buffer is never written.
  await page.keyboard.press("ControlOrMeta+a");
  await page.keyboard.press("Backspace");
  await page.keyboard.press("ControlOrMeta+w");
  await expect(page.locator(".editor-tab")).toHaveCount(0);

  // Unloading saves every dirty copy and carries what's left into the draft before the chip parks.
  await runCommand(page, "Unload Session");
  await showParked(page);
  await expect(page.locator(".session-chip.unloaded")).toHaveCount(1);
  await expect(page.locator(".toast", { hasText: "Couldn't save" })).toHaveCount(0);
  const carried = await page.evaluate(() =>
    Object.keys(window.sessionStorage).filter((key) => key.includes(":editor-edits:")),
  );
  expect(carried).toEqual([]);
  await page.locator(".session-chip.unloaded").click();
  await expect(page.locator(".session-chip.unloaded")).toHaveCount(0);
});

test("unsaved text carried for a file that no longer exists is dropped, and the toast says so", async ({
  page,
  weavie,
}) => {
  const slot = await activeSessionSlot(page);
  const key = `weavie-session-draft:editor-edits:local:${slot}`;
  const edits = { [join(weavie.workspace, "gone.txt")]: "lost" };
  // Seed storage at pagehide so the outgoing editor cannot consume the draft before reload.
  await page.evaluate(
    ([k, v]) => {
      window.addEventListener("pagehide", () => window.sessionStorage.setItem(k, v), {
        once: true,
      });
    },
    [key, JSON.stringify(edits)],
  );

  await page.reload();
  await expect(page.locator(".toast")).toHaveText([
    "Dropped unsaved changes to gone.txt: the file no longer exists",
  ]);
  await expect.poll(() => page.evaluate((k) => window.sessionStorage.getItem(k), key)).toBeNull();
});
