import { basename } from "node:path";
import { expect, type Locator, type Page } from "@playwright/test";
import { mediaTypeOf } from "../../src/editor/media/media-types";
import { frames } from "./render-budget";
import type { WeavieWindow } from "./weavie-window";

// The editor chunk is deferred past the shell's first paint, so it isn't up when the splash clears — it stamps
// `data-ready` on `.editor` once Monaco is live. Editor-driving helpers wait on this; non-editor tests don't.
// The ceiling tracks the app's own EDITOR_INIT_MS cold-boot deadline: on the remote worker hop under a loaded CI
// box the boot legitimately runs tens of seconds, so waiting less than the app allows would flake the wait, not
// the app. Pair with test.slow() on @cross editor tests so the whole test has budget beyond just this wait.
export async function awaitEditorReady(page: Page): Promise<void> {
  await expect(page.locator(".editor")).toHaveAttribute("data-ready", "true", { timeout: 60_000 });
}

// The published `--editor-font-family` CSS var updates synchronously, but Monaco's own remeasure against
// the loaded webfont (triggered off `document.fonts` readiness) is scheduled, not same-tick — so a rendered
// `.view-line`'s computed font can still lag the published value right after a file/pane opens. Wait for the
// webfont load and give the editor a frame to lay out against it before reading computed typography.
export async function awaitFontsSettled(page: Page): Promise<void> {
  await page.evaluate(() => document.fonts.ready);
  await frames(page, 2);
}

/** Unfolds the rail's parked (unloaded) sessions, which start collapsed, so their chips can be targeted. */
export async function showParked(page: Page): Promise<void> {
  const toggle = page.locator('.session-rail-parked[aria-expanded="false"]');
  await page.locator(".session-rail-parked").waitFor();
  if ((await toggle.count()) > 0) {
    await toggle.click();
  }
  await expect(page.locator('.session-rail-parked[aria-expanded="true"]')).toBeVisible();
}

export async function activeSessionSlot(page: Page): Promise<string> {
  const active = page.locator(".session-chip.active");
  await expect(active).toHaveCount(1);
  const slot = await active.getAttribute("data-session-slot");
  if (slot === null) {
    throw new Error("The selected session chip has no slot.");
  }
  return slot;
}

export async function waitForSessionSwitch(page: Page, previousSlot: string): Promise<string> {
  await expect
    .poll(async () => {
      const slot = await activeSessionSlot(page);
      return slot === previousSlot ? null : slot;
    })
    .not.toBeNull();
  return activeSessionSlot(page);
}

// Open a workspace file through the omnibar's "Go to File" and wait until the editor is ACTUALLY showing it.
// The first fuzzy match is auto-selected, so typing the name and pressing Enter opens it.
export async function openFile(page: Page, name: string): Promise<void> {
  await awaitEditorReady(page);
  await page.locator(".tb-omnibar-input").click();
  await page.locator(".tb-omnibar-input").fill(name);
  await expect(page.locator(".tb-omnibar-row", { hasText: name }).first()).toBeVisible();
  await page.locator(".tb-omnibar-input").press("Enter");
  await expect(page.locator(".editor-tab", { hasText: name })).toBeVisible();
  // The tab appears (and its active state + the current-file flip) BEFORE the Monaco model swap lands — that
  // swap is an async host round-trip. Typing in the gap leaks into the outgoing model, so wait for the editor
  // to actually bind this file (data-active-file, stamped on the real swap). Media files never bind a model.
  if (mediaTypeOf(name) === null) {
    const escaped = name.replace(/[.*+?^${}()|[\]\\]/g, "\\$&"); // every regex metachar, backslash included
    await expect(page.locator(".editor")).toHaveAttribute(
      "data-active-file",
      new RegExp(`[\\\\/]${escaped}$`),
    );
    await awaitEditorLaidOut(page);
  }
}

export async function clickOmnibarRowThroughToast(page: Page, toastText: string): Promise<void> {
  // Query and measure in one turn: evaluateAll's captured row array can detach during a results refresh.
  const covered = await page.evaluate((text) => {
    const notification = [...document.querySelectorAll(".toast")].find((element) =>
      element.textContent?.includes(text),
    );
    if (notification === undefined) throw new Error("The toast must be attached.");
    const toastBounds = notification.getBoundingClientRect();
    const elements = document.querySelectorAll(".tb-omnibar-row");
    for (const [index, element] of elements.entries()) {
      const rowBounds = element.getBoundingClientRect();
      const left = Math.max(rowBounds.left, toastBounds.left);
      const right = Math.min(rowBounds.right, toastBounds.right);
      const top = Math.max(rowBounds.top, toastBounds.top);
      const bottom = Math.min(rowBounds.bottom, toastBounds.bottom);
      if (right > left && bottom > top) {
        const x = (left + right) / 2;
        const y = (top + bottom) / 2;
        return {
          index,
          position: { x: x - rowBounds.left, y: y - rowBounds.top },
          ownsHit: document.elementFromPoint(x, y)?.closest(".tb-omnibar-row") === element,
        };
      }
    }
    return null;
  }, toastText);
  if (covered === null) {
    throw new Error("No omnibar result is covered by the toast.");
  }
  expect(covered.ownsHit).toBe(true);
  await page.locator(".tb-omnibar-row").nth(covered.index).click({ position: covered.position });
}

// Wait until Monaco has actually drawn the file, not merely bound it. Two things can leave the editor holding
// a model it isn't showing: the viewport clamped to `max(5, container.clientHeight)` because the container was
// momentarily 0-height, and a render that hasn't caught up with a viewport that already reports the right size.
// Either way the DOM holds one line and every locator addressing another waits out the whole test budget with
// nothing to report, so check the rendered output directly and not just the derived height.
export async function awaitEditorLaidOut(page: Page): Promise<void> {
  await expect
    .poll(
      () =>
        page.evaluate(() => {
          const editor = (window as WeavieWindow).__WEAVIE_EDITOR__;
          const container = document.querySelector(".editor-surface .editor");
          if (editor === undefined || container === null) {
            return null;
          }
          const heightDiff = editor.getLayoutInfo().height - container.clientHeight;
          if (heightDiff !== 0) {
            return heightDiff;
          }
          const modelLineCount = editor.getModel()?.getLineCount() ?? 0;
          const renderedLineCount = document.querySelectorAll(".view-line").length;
          return modelLineCount > 1 && renderedLineCount <= 1 ? -1 : 0;
        }),
      {
        message:
          "Monaco never drew the file's lines (viewport clamped, or the render never landed)",
      },
    )
    .toBe(0);
}

export async function openCommandPalette(page: Page): Promise<void> {
  // Escape outside an open palette can interrupt the running agent.
  if (await page.locator(".tb-omnibar-box.open").isVisible()) {
    await page.keyboard.press("Escape");
    await expect(page.locator(".tb-omnibar-box")).not.toHaveClass(/\bopen\b/);
  }
  await page.keyboard.press("ControlOrMeta+Shift+p");
  await expect(page.locator(".tb-omnibar-box")).toHaveClass(/\bopen\b/, { timeout: 1000 });
  await expect(page.locator(".tb-omnibar-input")).toBeFocused();
}

export async function openSearch(page: Page): Promise<void> {
  await page.keyboard.press("ControlOrMeta+Shift+f");
  await expect(page.locator(".search-panel")).toBeVisible({ timeout: 1000 });
  await expect(page.locator(".search-input")).toBeFocused();
}

export async function runCommand(page: Page, title: string): Promise<void> {
  await (await promptCommand(page, title))();
}

/** Opens the palette on a command and returns its pick, so a test can act while the palette is open. */
export async function promptCommand(page: Page, title: string): Promise<() => Promise<void>> {
  await openCommandPalette(page);
  // Command mode is signalled by a leading ">"; keep it on the filled value (a bare fill would drop to
  // file search).
  await page.locator(".tb-omnibar-input").fill(`>${title}`);
  // Select the exact command title; fuzzy ranking can put a longer matching title first.
  const exactTitle = new RegExp(`^${title.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")}$`);
  return async () => {
    await page
      .locator(".tb-omnibar-row")
      .filter({ has: page.locator(".tb-row-leaf", { hasText: exactTitle }) })
      .click();
    await expect(page.locator(".tb-omnibar-box")).not.toHaveClass(/\bopen\b/);
  };
}

export async function dismissAutomaticInferenceOffer(page: Page): Promise<void> {
  const offer = page.locator(".toast", { hasText: "Let Weavie use automatic inference" });
  await expect(offer).toBeVisible();
  await page.keyboard.press("Escape");
  await offer.getByRole("button", { name: "Dismiss", exact: true }).click();
  await expect(offer).toHaveCount(0);
}

export async function allowAutomaticInference(page: Page): Promise<void> {
  const offer = page.locator(".toast", { hasText: "Let Weavie use automatic inference" });
  await expect(offer).toBeVisible();
  await expect(offer).not.toHaveClass(/toast-timed/);
  await expect(offer.getByRole("button", { name: "Allow", exact: true })).toHaveText("Allow");
  await offer.getByRole("button", { name: /Allow/ }).click();
  await expect(offer).toHaveCount(0);
  await expect(page.locator(".toast", { hasText: "Automatic inference enabled." })).toBeVisible();
}

async function composeSession(
  page: Page,
  seed: { branch: string; provider: string },
): Promise<Locator> {
  await page.locator(".session-rail-add").click();
  const inbox = page.locator(".session-inbox");
  await inbox.getByRole("combobox", { name: "Agent provider" }).selectOption(seed.provider);
  await inbox.getByRole("textbox", { name: "Branch for the new session" }).fill(seed.branch);
  return inbox;
}

export async function createSession(
  page: Page,
  seed: { branch: string; provider: string },
): Promise<void> {
  const inbox = await composeSession(page, seed);
  await inbox.getByRole("button", { name: "Start", exact: true }).click();
  await expect(inbox).toBeHidden();
  await expect(page.locator(`.session-chip.active[title^="${seed.branch} —"]`)).toBeVisible();
}

/** Starts a session in the repository at `repo`, picked by path, and waits for it to be the selected one. */
export async function createSessionInRepo(
  page: Page,
  seed: { branch: string; provider: string; repo: string },
): Promise<void> {
  const inbox = await composeSession(page, seed);
  await inbox
    .getByRole("combobox", { name: "Repository", exact: true })
    .selectOption({ label: "Other…" });
  const path = inbox.getByRole("textbox", { name: "Repository path" }).first();
  await path.fill(seed.repo);
  await path.press("Enter");
  await expect(inbox).toBeHidden();
  await expect(
    page.locator(`.session-chip.active[title^="${basename(seed.repo)} / ${seed.branch} —"]`),
  ).toBeVisible();
}

// Asserts a reveal landed: the editor is showing `file` (a workspace-relative path) with the caret on `line`.
export async function expectRevealed(page: Page, file: string, line: number): Promise<void> {
  const pattern = file
    .split("/")
    .map((part) => part.replace(/[.*+?^${}()|[\]\\]/g, "\\$&"))
    .join("[\\\\/]");
  await expect(page.locator(".editor")).toHaveAttribute(
    "data-active-file",
    new RegExp(`[\\\\/]${pattern}$`),
  );
  await expect
    .poll(() => page.evaluate(() => window.__WEAVIE_EDITOR__?.getPosition()?.lineNumber))
    .toBe(line);
}

// Click into Monaco: focuses the editor pane and puts the caret on the first rendered line.
//
// The target is a `.view-line`, never the `.view-lines` container. Monaco sizes that container to the whole
// scrollable content — with `scrollBeyondLastLine` a 7-line file is 853px tall inside a 709px viewport — and
// Playwright reveals an element before clicking it. The browser satisfies that by natively scrolling the
// `overflow:hidden` ancestor, which Monaco deliberately folds back into its own scroll position
// (`editorScrollbar.ts`'s `onBrowserDesperateReveal`). The editor ends scrolled to its maximum, rendering only
// the file's last line, and every later locator for any other line matches nothing. A single `.view-line` is
// one line tall and always inside the viewport, so the reveal is a no-op.
export async function clickIntoEditor(page: Page): Promise<void> {
  await awaitEditorReady(page);
  // Near the line's start, not its centre: a line's box spans the whole content width, so on a short line the
  // centre lands on the git-blame annotation injected after the code — which owns that click and swallows it,
  // leaving the editor unfocused.
  await page
    .locator(".monaco-editor .view-line")
    .first()
    .click({ position: { x: 4, y: 4 } });
}

// Type text at the current caret in the focused Monaco editor. Callers place the caret themselves (a click
// into the editor, Home/End); typing does not move it first.
export async function typeInEditor(page: Page, text: string): Promise<void> {
  await awaitEditorReady(page);
  await page.keyboard.type(text);
}

// macOS Monaco binds nothing to ⌘Home/⌘End (its `mac` entry replaces the primary), and Playwright sends a bare
// Home/End there as scrollTo…OfDocument, which leaves a text field's caret where it was.
const documentNavKeys =
  process.platform === "darwin"
    ? {
        start: "Meta+ArrowUp",
        end: "Meta+ArrowDown",
        lineStart: "Meta+ArrowLeft",
        lineEnd: "Meta+ArrowRight",
      }
    : { start: "Control+Home", end: "Control+End", lineStart: "Home", lineEnd: "End" };

/** Moves the caret to the start of the focused editor's document. */
export function pressDocumentStart(page: Page): Promise<void> {
  return page.keyboard.press(documentNavKeys.start);
}

/** Moves the caret to the end of the focused editor's document. */
export function pressDocumentEnd(page: Page): Promise<void> {
  return page.keyboard.press(documentNavKeys.end);
}

/** Moves the caret to the start of its line in the focused editor or text field. */
export function pressLineStart(page: Page): Promise<void> {
  return page.keyboard.press(documentNavKeys.lineStart);
}

/** Moves the caret to the end of its line in the focused editor or text field. */
export function pressLineEnd(page: Page): Promise<void> {
  return page.keyboard.press(documentNavKeys.lineEnd);
}

/** Clicks the middle of `target` by its point, as a user does a view zone that Monaco's text layer covers. */
export async function clickPoint(
  page: Page,
  target: Locator,
): Promise<{ x: number; y: number; width: number; height: number }> {
  await expect(target).toBeInViewport();
  const box = (await target.boundingBox())!;
  await page.mouse.click(box.x + box.width / 2, box.y + box.height / 2);
  return box;
}
