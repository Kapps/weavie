import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Locator, Page } from "@playwright/test";
import { allowAutomaticInference } from "../harness/actions";
import { expectCenteredInPaneHead } from "../harness/alignment";
import { expect, test, touchSession } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import {
  documentFullscreen,
  landscapeMedia,
  renderedFit,
  zoomMatrix,
} from "../harness/media-fixtures";
import { PNG_B64 } from "../harness/pasted-image";
import { offerTinyWorkflow } from "../harness/workflows";

const sgrPayload = (data: string): string => (data.startsWith("\u001b[") ? data.slice(2) : data);

// Records whether `target` turns disabled from the moment this resolves, so a disable-then-re-enable cycle
// that completes faster than Playwright's DOM polling is still seen. Await it before triggering the change:
// an unawaited install races the trigger, which Playwright runs concurrently. Returns the recorded result.
async function watchForDisabled(
  target: import("@playwright/test").Locator,
): Promise<() => Promise<boolean>> {
  await target.evaluate((element) => {
    const select = element as HTMLSelectElement & { sawDisabled?: boolean };
    select.sawDisabled = select.disabled;
    new MutationObserver((_, observer) => {
      if (select.disabled) {
        select.sawDisabled = true;
        observer.disconnect();
      }
    }).observe(select, { attributes: true, attributeFilter: ["disabled"] });
  });
  return () =>
    target.evaluate(
      (element) => (element as HTMLSelectElement & { sawDisabled?: boolean }).sawDisabled === true,
    );
}

async function pasteImage(target: import("@playwright/test").Locator, b64: string): Promise<void> {
  await target.evaluate((element, encoded) => {
    const binary = atob(encoded);
    const bytes = new Uint8Array(binary.length);
    for (let i = 0; i < binary.length; i += 1) {
      bytes[i] = binary.charCodeAt(i);
    }
    const clipboard = new DataTransfer();
    clipboard.items.add(new File([bytes], "mobile.png", { type: "image/png" }));
    element.dispatchEvent(
      new ClipboardEvent("paste", { clipboardData: clipboard, bubbles: true, cancelable: true }),
    );
  }, b64);
}

async function dispatchPaneTouch(
  target: import("@playwright/test").Locator,
  phase: "touchend" | "touchmove" | "touchstart",
  point: { x: number; y: number },
): Promise<boolean> {
  return target.evaluate(
    (element, touchEvent) => {
      const touch = new Touch({
        identifier: 1,
        target: element,
        clientX: touchEvent.point.x,
        clientY: touchEvent.point.y,
        pageX: touchEvent.point.x,
        pageY: touchEvent.point.y,
        screenX: touchEvent.point.x,
        screenY: touchEvent.point.y,
      });
      const position =
        touchEvent.phase === "touchend"
          ? { changedTouches: [touch] }
          : {
              changedTouches: [touch],
              targetTouches: [touch],
              touches: [touch],
            };
      return element.dispatchEvent(
        new TouchEvent(touchEvent.phase, {
          bubbles: true,
          cancelable: true,
          ...position,
        }),
      );
    },
    { phase, point },
  );
}

async function terminalRows(
  page: import("@playwright/test").Page,
  pane: "claude" | "shell",
): Promise<number> {
  return page.evaluate((targetPane) => {
    const terminal = Object.entries(window.__WEAVIE_TERMINALS__ ?? {}).find(([key]) =>
      key.endsWith(`:${targetPane}`),
    )?.[1];
    if (terminal === undefined) {
      throw new Error(`Missing ${targetPane} terminal`);
    }
    return terminal.rows;
  }, pane);
}

async function pasteThroughNativeTerminalInput(
  page: import("@playwright/test").Page,
  pane: "claude" | "shell",
  text: string,
): Promise<void> {
  const surface = page.locator(`.terminal-surface[data-kind="terminal:${pane}"]`);
  const input = surface.locator(".xterm-helper-textarea");
  await expect(input).toBeVisible();
  const bounds = await input.boundingBox();
  if (bounds === null) {
    throw new Error(`Missing ${pane} terminal input bounds`);
  }
  expect(bounds.width).toBeGreaterThanOrEqual(80);
  expect(bounds.height).toBeGreaterThanOrEqual(32);
  const point = { x: bounds.x + bounds.width / 2, y: bounds.y + bounds.height / 2 };
  expect(await dispatchPaneTouch(input, "touchstart", point)).toBe(true);
  expect(await dispatchPaneTouch(input, "touchend", point)).toBe(true);
  await input.tap();
  await expect(input).toBeFocused();

  const result = await input.evaluate(
    (element, request) => {
      const terminal = Object.entries(window.__WEAVIE_TERMINALS__ ?? {}).find(([key]) =>
        key.endsWith(`:${request.pane}`),
      )?.[1];
      if (terminal === undefined || !(element instanceof HTMLTextAreaElement)) {
        throw new Error(`Missing ${request.pane} terminal input`);
      }
      const input: string[] = [];
      const subscription = terminal.onData((data) => input.push(data));
      const clipboard = new DataTransfer();
      clipboard.setData("text/plain", request.text);
      const clipboardPasteAllowed = element.dispatchEvent(
        new ClipboardEvent("paste", { clipboardData: clipboard, bubbles: true, cancelable: true }),
      );
      element.value = `${request.text} fallback`;
      element.dispatchEvent(
        new InputEvent("input", { bubbles: true, data: null, inputType: "insertFromPaste" }),
      );
      const contextMenuAllowed = element.dispatchEvent(
        new MouseEvent("contextmenu", {
          bubbles: true,
          cancelable: true,
          clientX: request.x,
          clientY: request.y,
        }),
      );
      subscription.dispose();
      return {
        clipboardPasteAllowed,
        contextMenuAllowed,
        data: input,
        value: element.value,
      };
    },
    { pane, text, x: point.x, y: point.y },
  );
  expect(result).toMatchObject({
    clipboardPasteAllowed: false,
    contextMenuAllowed: true,
    value: "",
  });
  expect(result.data).toHaveLength(2);
  expect(result.data[0]).toContain(text);
  expect(result.data[1]).toContain(`${text} fallback`);
}

test.use({
  colorScheme: "light",
  fakeScript: {
    steps: [{ op: "hook", request: { hook_event_name: "SessionStart", source: "startup" } }],
  },
  preNavigate: {
    run: (page) =>
      page.addInitScript(() => {
        Object.defineProperty(navigator, "standalone", { configurable: true, value: true });
        if (window.visualViewport !== null) {
          Object.defineProperty(window.visualViewport, "height", {
            configurable: true,
            value: window.innerHeight - 64,
          });
        }
      }),
  },
});

const NAMEABLE_DRAFT =
  "the mobile branch inference field should fill itself from the prompt the user has just written here";
const VAGUE_DRAFT =
  "something in the mobile inbox is not right and it would be good if someone looked at it";

// One finger that goes down at `(x, y)`; each event is offset from there.
function fingerFrom(page: Page, x: number, y: number) {
  const touch = touchSession(page);
  return async (type: string, dx: number, dy: number) => {
    // The finger holds still before it lifts: a lift at the speed of back-to-back moves flings whatever the browser
    // panned, and the browser then spends the next tap on stopping that fling. Held in real time, so every touch
    // keeps the browser's own, ever-later timestamp.
    if (type === "touchEnd") await page.waitForTimeout(100);
    return touch.send("Input.dispatchTouchEvent", {
      type,
      touchPoints: type === "touchEnd" ? [] : [{ x: x + dx, y: y + dy }],
    });
  };
}

// A deliberate pull down from `x` in the head every surface has at its top.
async function pullForCommands(page: Page, x: number): Promise<void> {
  const finger = fingerFrom(page, x, 18);
  await finger("touchStart", 0, 0);
  await finger("touchMove", 0, 24);
  await finger("touchMove", 0, 90);
  await finger("touchEnd", 0, 90);
}

test("mobile commands open by a pull on every surface and execute a tapped result", async ({
  page,
}) => {
  const palette = page.getByRole("combobox", { name: "Command palette", exact: true });
  await expect(page.locator(".mobile-surface-bar button")).toHaveText([
    "Sessions",
    "Agent",
    "Code",
    "Shell",
  ]);
  for (const surface of ["Sessions", "Agent", "Code", "Shell"]) {
    await page.getByRole("button", { name: surface, exact: true }).tap();
    await pullForCommands(page, 195);
    await expect(palette).toBeVisible();
    await expect(palette).toBeFocused();
    await expect(palette).toHaveValue(">");
    await page.getByRole("button", { name: "Close command bar", exact: true }).tap();
    await expect(palette).toBeHidden();
  }

  // A head offers the pull across its controls: this one starts on the shell's tab.
  await expect(page.locator(".shell-tab-main")).toBeVisible();
  await pullForCommands(page, 60);
  await page.evaluate(() => {
    const viewport = window.visualViewport!;
    Object.defineProperties(viewport, {
      height: { configurable: true, value: 360 },
      offsetTop: { configurable: true, value: 24 },
    });
    viewport.dispatchEvent(new Event("resize"));
  });
  await expect
    .poll(() =>
      page.locator(".tb-omnibar.open").evaluate((element) => {
        const bounds = element.getBoundingClientRect();
        const viewport = window.visualViewport!;
        return (
          bounds.top >= viewport.offsetTop && bounds.bottom <= viewport.offsetTop + viewport.height
        );
      }),
    )
    .toBe(true);
  await palette.fill(">New File");
  await page
    .locator(".tb-omnibar-row")
    .filter({ has: page.locator(".tb-row-leaf", { hasText: /^New File$/ }) })
    .tap();
  await expect(palette).toBeHidden();
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Code");
  await expect(page.locator(".editor-tab.active")).toContainText("Untitled");
  const editor = page.locator(".monaco-editor .view-lines").first();
  await dispatchPaneTouch(editor, "touchstart", { x: 160, y: 140 });
  await dispatchPaneTouch(editor, "touchmove", { x: 160, y: 230 });
  await dispatchPaneTouch(editor, "touchend", { x: 160, y: 230 });
  await expect(palette).toBeHidden();
  await expect(page.locator(".mobile-command-pull")).toHaveCount(0);
  // The open file's tab is the editor's way to commands.
  const tab = (await page.locator(".editor-tab.active").boundingBox())!;
  await pullForCommands(page, tab.x + tab.width / 2);
  await expect(palette).toBeVisible();
});

test("pulling from the empty editor opens commands only after a deliberate downward release", async ({
  page,
}) => {
  await page.getByRole("button", { name: "Code", exact: true }).tap();
  const heading = page.locator(".editor-empty-wordmark");
  const bounds = await heading.boundingBox();
  expect(bounds).not.toBeNull();
  const x = bounds!.x + bounds!.width / 2;
  const y = bounds!.y + bounds!.height / 2;
  const palette = page.getByRole("combobox", { name: "Command palette", exact: true });
  const finger = fingerFrom(page, x, y);

  await finger("touchStart", 0, 0);
  await finger("touchMove", 0, 24);
  await expect(
    page.getByRole("status", { name: "" }).filter({ hasText: "Pull for commands" }),
  ).toBeVisible();
  await finger("touchEnd", 0, 24);
  await expect(palette).toBeHidden();

  await finger("touchStart", 0, 0);
  await finger("touchMove", 80, 8);
  await finger("touchEnd", 80, 8);
  await expect(palette).toBeHidden();

  await finger("touchStart", 0, 0);
  await finger("touchMove", 0, 24);
  await finger("touchMove", 0, 90);
  await expect(page.locator(".mobile-command-pull")).toHaveText("Release for commands");
  await expect(palette).toBeHidden();
  await finger("touchEnd", 0, 90);
  await expect(palette).toBeVisible();
  await expect(palette).toBeFocused();
  await page.getByRole("button", { name: "Close command bar", exact: true }).tap();
  await expect(palette).toBeHidden();

  await page.setViewportSize({ width: 390, height: 350 });
  const empty = page.locator(".editor-empty");
  // The compact shell applies the viewport in a resize callback; scrolling before it runs clamps to zero.
  await expect
    .poll(() => empty.evaluate((element) => element.scrollHeight - element.clientHeight))
    .toBeGreaterThan(0);
  await empty.evaluate((element) => {
    element.scrollTop = 30;
  });
  expect(await empty.evaluate((element) => element.scrollTop)).toBeGreaterThan(0);
  await dispatchPaneTouch(empty, "touchstart", { x: 160, y: 140 });
  await dispatchPaneTouch(empty, "touchmove", { x: 160, y: 230 });
  await dispatchPaneTouch(empty, "touchend", { x: 160, y: 230 });
  await expect(palette).toBeHidden();
  await expect(page.locator(".mobile-command-pull")).toHaveCount(0);
});

test.describe("configured branch inference", () => {
  test.use({ inference: "success", automaticInference: true });

  test("fills the compact branch field with the inferred name", async ({ page }) => {
    const inbox = page.locator(".session-inbox");
    await inbox.getByRole("combobox", { name: "Agent provider" }).selectOption("claude");
    await inbox.getByRole("textbox", { name: "Prompt for a new session" }).fill(NAMEABLE_DRAFT);

    await expect(inbox.getByRole("textbox", { name: "Branch for the new session" })).toHaveValue(
      "fix/mobile-branch-inference",
    );
    await expect(inbox.getByRole("alert")).toHaveCount(0);
  });
});

test.describe("vague branch inference", () => {
  test.use({ inference: "needsDetail", automaticInference: true });

  test("keeps listening until the prompt names a task", async ({ page }) => {
    const inbox = page.locator(".session-inbox");
    await inbox.getByRole("combobox", { name: "Agent provider" }).selectOption("claude");
    const composer = inbox.getByRole("textbox", { name: "Prompt for a new session" });
    await composer.fill(VAGUE_DRAFT);

    const branch = inbox.getByRole("textbox", { name: "Branch for the new session" });
    await expect(branch).toHaveAttribute("placeholder", "Say more, or type a branch name");

    await composer.fill(`${VAGUE_DRAFT} when the compact branch field is used`);
    await expect(branch).toHaveValue("fix/mobile-branch-inference");
    await expect(inbox.getByRole("alert")).toHaveCount(0);
  });
});

test.describe("re-suggesting a branch", () => {
  test.use({ inference: "success", automaticInference: true });

  test("replaces a typed name when asked for another suggestion", async ({ page }) => {
    const inbox = page.locator(".session-inbox");
    await inbox.getByRole("combobox", { name: "Agent provider" }).selectOption("claude");
    await inbox.getByRole("textbox", { name: "Prompt for a new session" }).fill(NAMEABLE_DRAFT);

    const branch = inbox.getByRole("textbox", { name: "Branch for the new session" });
    await expect(branch).toHaveValue("fix/mobile-branch-inference");

    await branch.fill("mine/hand-written");
    await inbox.getByRole("button", { name: "Suggest a branch name again" }).click();
    await expect(branch).toHaveValue("fix/mobile-branch-inference");
  });
});

test.describe("failed branch inference", () => {
  test.use({
    inference: "failure",
    automaticInference: true,
    // Terminal Claude needs a role-free workflow in the catalog to request a suggestion.
    workspaceSeed: { run: offerTinyWorkflow },
  });

  test("leaves the branch blank and requires manual input", async ({ page }) => {
    const inbox = page.locator(".session-inbox");
    await inbox.getByRole("combobox", { name: "Agent provider" }).selectOption("claude");
    await inbox.getByRole("textbox", { name: "Prompt for a new session" }).fill(NAMEABLE_DRAFT);

    const branch = inbox.getByRole("textbox", { name: "Branch for the new session" });
    await expect(branch).toHaveValue("");
    await expect(inbox.locator(".session-composer-branch").getByRole("alert")).toHaveText(
      "Branch suggestion failed: Claude inference exited with code 7. Type a branch to continue.",
    );
    await expect(inbox.locator(".session-composer-workflow").getByRole("alert")).toHaveText(
      "Workflow suggestion failed: Claude inference exited with code 7.",
    );
    await expect(inbox.getByRole("button", { name: "Start", exact: true })).toBeDisabled();
    await branch.fill("fix/manual-branch-inference");
    await expect(inbox.getByRole("button", { name: "Start", exact: true })).toBeEnabled();
  });
});

test.describe("automatic inference permission", () => {
  test.use({
    inference: "success",
    automaticInference: false,
    dismissInferenceOffer: false,
  });

  test("allows inference from the notification before suggesting a branch", async ({ page }) => {
    const app = page.locator(".app");
    await app.evaluate((element) => {
      (element as HTMLElement).style.setProperty("--mobile-pane-safe-area-top", "47px");
    });
    await page.getByRole("button", { name: "Code", exact: true }).click();
    const offer = page.locator(".toast", { hasText: "Let Weavie use automatic inference" });
    const geometry = await offer.evaluate((toast) => {
      const paneChrome = Array.from(document.querySelectorAll(".pane-head, .pane-tabs"))
        .map((chrome) => chrome.getBoundingClientRect())
        .filter((chrome) => chrome.width > 0 && chrome.height > 0);
      if (paneChrome.length === 0) {
        throw new Error("mobile pane chrome not rendered");
      }
      const message = toast.querySelector<HTMLElement>(".toast-msg");
      if (message === null) {
        throw new Error("mobile toast message not rendered");
      }
      const toastBounds = toast.getBoundingClientRect();
      return {
        chromeBottom: Math.max(...paneChrome.map((chrome) => chrome.bottom)),
        messageWidth: message.getBoundingClientRect().width,
        toastTop: toastBounds.top,
        toastWidth: toastBounds.width,
        viewportWidth: window.innerWidth,
      };
    });
    expect(geometry.toastTop).toBeGreaterThanOrEqual(geometry.chromeBottom);
    expect(geometry.toastWidth).toBeGreaterThan(geometry.viewportWidth * 0.8);
    expect(geometry.messageWidth).toBeGreaterThan(geometry.toastWidth / 3);
    await allowAutomaticInference(page);

    await page.getByRole("button", { name: "Sessions", exact: true }).click();
    const inbox = page.locator(".session-inbox");
    await inbox.getByRole("combobox", { name: "Agent provider" }).selectOption("claude");
    await inbox.getByRole("textbox", { name: "Prompt for a new session" }).fill(NAMEABLE_DRAFT);

    await expect(inbox.getByRole("textbox", { name: "Branch for the new session" })).toHaveValue(
      "fix/mobile-branch-inference",
    );
  });
});

test("focusing the recent-files search keeps the app viewport fixed", async ({ page }) => {
  const viewport = await page.locator('meta[name="viewport"]').getAttribute("content");
  expect(viewport).toContain("maximum-scale=1");
  expect(viewport).toContain("user-scalable=no");

  await page.getByRole("button", { name: "Code", exact: true }).click();
  await page.getByRole("button", { name: "Recent", exact: true }).click();

  await expect(page.getByPlaceholder("Search recent files…")).toBeFocused();
});

async function startFakeAcpSession(page: Page, prompt: string, branch: string): Promise<void> {
  const inbox = page.locator(".session-inbox");
  await inbox.getByRole("combobox", { name: "Agent provider" }).selectOption("fake-acp");
  await inbox.getByRole("textbox", { name: "Prompt for a new session" }).fill(prompt);
  await inbox.getByRole("textbox", { name: "Branch for the new session" }).fill(branch);
  await inbox.getByRole("button", { name: "Start", exact: true }).tap();
}

test("touching the agent panel only focuses the composer when its input is tapped", async ({
  page,
}) => {
  await startFakeAcpSession(page, "Check touch focus", "bug/touch-focus");

  const surface = page.locator(".agent-surface");
  const composer = surface.locator("[data-agent-composer] textarea");
  await expect(surface).toContainText("echo: Check touch focus");
  await composer.evaluate((element) => {
    element.addEventListener("focus", () => {
      const count = Number(element.getAttribute("data-test-focus-count"));
      element.setAttribute("data-test-focus-count", String(count + 1));
    });
  });

  for (const width of [390, 1280]) {
    await test.step(`${width}px touch viewport`, async () => {
      await page.setViewportSize({ width, height: 844 });
      await composer.evaluate((element) => {
        // Start with the keyboard dismissed, and catch even a transient focus during a tap.
        (element as HTMLTextAreaElement).blur();
        element.setAttribute("data-test-focus-count", "0");
      });

      const reply = surface.getByText("echo: Check touch focus", { exact: true });
      await reply.tap();
      // Safari's tap: a touch pointerdown, then a click mislabelled pointerType "mouse" (WebKit 282988).
      await reply.evaluate((element) => {
        const init = { bubbles: true, button: 0, detail: 1, isPrimary: true };
        element.dispatchEvent(new PointerEvent("pointerdown", { ...init, pointerType: "touch" }));
        element.dispatchEvent(new PointerEvent("click", { ...init, pointerType: "mouse" }));
      });
      await surface.locator(".pane-label").tap();
      const control = surface.locator(".agent-status-axis").first();
      await control.tap();
      await expect(surface.getByRole("listbox")).toBeVisible();
      await control.tap();
      await expect(surface.getByRole("listbox")).toHaveCount(0);
      const run = surface.getByRole("button", { name: "Run", exact: true });
      await expect(run).toBeDisabled();
      await run.tap({ force: true });
      await expect(composer).not.toBeFocused();
      await expect(composer).toHaveAttribute("data-test-focus-count", "0");

      await composer.tap();
      await expect(composer).toBeFocused();
      await page.keyboard.insertText(`Typed at ${width}px`);
      await expect(composer).toHaveValue(`Typed at ${width}px`);
      await run.tap();
      await expect(surface).toContainText(`echo: Typed at ${width}px`);
      await expect(composer).toHaveValue("");
    });
  }
});

test("a findings card steps, opens rows and plays by taps", async ({ page }) => {
  const find = (id: string, extra: object = {}) =>
    JSON.stringify({ id, title: `Finding ${id}`, ...extra });
  // Parallel calls report last first, so the card lists "one" then "two".
  await startFakeAcpSession(
    page,
    `block-parallel:claude:pinFinding:${find("two", {
      points: [{ head: "A point", text: "The point in full." }],
    })}\n${find("one")}`,
    "bug/touch-findings",
  );
  const card = page.locator(".agent-surface .agent-finding");
  const title = card.locator(".agent-finding-title");
  await expect(title).toHaveText("Finding one");

  const head = page.locator(".agent-surface .pane-head");
  await expectCenteredInPaneHead(head.getByRole("button", { name: /Findings/ }));
  await expectCenteredInPaneHead(head.locator(".agent-status-line-compact"));

  await card.getByRole("button", { name: "Next Finding", exact: true }).tap();
  await expect(title).toHaveText("Finding two");
  await card.getByRole("button", { name: /^Finding 1:/ }).tap();
  await expect(title).toHaveText("Finding one");
  await card.getByRole("button", { name: /^Finding 2:/ }).tap();
  const row = card.locator("[data-finding-point]");
  await row.tap();
  await expect(row).toHaveAttribute("aria-expanded", "true");
  await expect(card.locator(".agent-finding-point-text")).toHaveText("The point in full.");

  await card.getByRole("button", { name: "Play Finding", exact: true }).tap();
  await expect(card).toHaveAttribute("data-playing", "");
  await page.locator(".agent-surface .pane-label").tap();
  await expect(card).not.toHaveAttribute("data-playing");
  await expect(card.locator(".agent-play-band")).toHaveCount(0);
});

// Holds every animation the page starts part-way through, until `releaseSlides` finishes them.
async function holdSlides(page: Page): Promise<void> {
  await page.evaluate(() => {
    const animate = Element.prototype.animate;
    const held: Animation[] = [];
    Object.assign(window, {
      releaseSlides() {
        Element.prototype.animate = animate;
        // One the page cancelled is over; finishing it would apply it again.
        for (const slide of held) if (slide.playState === "paused") slide.finish();
      },
    });
    Element.prototype.animate = function (...frames) {
      const slide = animate.apply(this, frames);
      slide.pause();
      slide.currentTime = 90;
      held.push(slide);
      return slide;
    };
  });
}

const releaseSlides = (page: Page): Promise<void> =>
  page.evaluate(() => (window as never as { releaseSlides: () => void }).releaseSlides());

// Flake 2026-12-13 01:15 UTC (Windows): https://github.com/kapps/weavie/actions/runs/49048431273/job/150873580962
// Play's tap was eaten stopping the fling left by the edge swipe's back-to-back moves; fingerFrom now holds still
// before it lifts, so no drag flings.
test("a sideways swipe on a findings card steps it and leaves scrolling alone", async ({
  page,
}) => {
  const find = (id: string, extra: object = {}) =>
    JSON.stringify({ id, title: `Finding ${id}`, ...extra });
  const columns = Array.from({ length: 8 }, (_, at) => ({ name: `Column ${at}`, type: "text" }));
  const table = { columns, rows: [columns.map((column) => `${column.name} holds a long value`)] };
  // Enough rows that the card is taller than the pane, which then scrolls.
  const points = Array.from({ length: 20 }, (_, at) => ({
    head: `Point ${at}`,
    text: "Its text.",
  }));
  // Parallel calls report last first, so the card lists "one", "two", "three".
  await startFakeAcpSession(
    page,
    `block-parallel:claude:pinFinding:${find("three")}\n${find("two", { table })}\n${find("one", { points })}`,
    "bug/swipe-findings",
  );
  const card = page.locator(".agent-surface .agent-finding");
  const title = card.locator(".agent-finding-title:not([inert])");
  await expect(title).toHaveText("Finding one");
  // One finger down on `from`, through each offset in `path`, and up at the last.
  const drag = async (from: Locator, path: [number, number][], startX?: number): Promise<void> => {
    // The card resizes as it shows another finding; the finger goes down once its target has settled.
    await from.tap({ trial: true });
    const box = (await from.boundingBox())!;
    const finger = fingerFrom(page, startX ?? box.x + box.width / 2, box.y + box.height / 2);
    await finger("touchStart", 0, 0);
    for (const [dx, dy] of path) await finger("touchMove", dx, dy);
    await finger("touchEnd", ...path.at(-1)!);
  };
  // One finger about to go down at `x`, level with the middle of `on` once that has settled.
  const fingerOn = async (on: Locator, x: number) => {
    await on.tap({ trial: true });
    const box = (await on.boundingBox())!;
    return fingerFrom(page, x, box.y + box.height / 2);
  };
  const swipe = (from: Locator, dx: number, startX?: number): Promise<void> =>
    drag(
      from,
      [0.25, 0.5, 1].map((part) => [dx * part, 0]),
      startX,
    );

  // A vertical drag scrolls the pane, and stays a scroll when it then turns sideways.
  const scroller = page.locator(".agent-surface .agent-transcript-scroller");
  const scrollTop = () => scroller.evaluate((element) => element.scrollTop);
  const row = card.locator("[data-finding-point]").nth(3);
  await row.scrollIntoViewIfNeeded();
  const before = await scrollTop();
  await drag(row, [
    [0, 20],
    [0, 60],
    [-80, 60],
    [-200, 60],
  ]);
  await expect.poll(scrollTop).not.toBe(before);
  await expect(title).toHaveText("Finding one");

  // With no finding before the first, the card gives a little under the finger and springs back.
  await swipe(row, 120);
  await expect(card).not.toHaveAttribute("data-swiping");
  await expect(title).toHaveText("Finding one");
  await expect(row).toHaveAttribute("aria-expanded", "false");

  // The card follows a finger held mid-swipe, the next finding beside it; a short drag lets go of it.
  const held = await fingerOn(title, 250);
  const beside = card.locator(".agent-finding-title[inert]");
  const left = async (locator: Locator) => (await locator.boundingBox())!.x;
  const rest = await left(title);
  const frame = async () => (await card.boundingBox())!;
  const whole = await frame();
  await held("touchStart", 0, 0);
  await held("touchMove", -20, 0);
  await held("touchMove", -100, 0);
  await expect(beside).toHaveText("Finding two");
  expect(await left(title)).toBe(rest - 100);
  expect(await left(beside)).toBe(
    rest - 100 + (await card.evaluate((element) => element.clientWidth)),
  );
  // Nothing moves up or down under a finger that is held.
  expect(await frame()).toEqual(whole);
  await held("touchMove", -30, 0);
  await held("touchEnd", -30, 0);
  await expect(beside).toHaveCount(0);
  await expect(title).toHaveText("Finding one");
  expect(await left(title)).toBe(rest);
  expect(await frame()).toEqual(whole);

  // A swipe that starts on a row steps the card and does not press the row.
  await swipe(row, -120);
  await expect(title).toHaveText("Finding two");
  await expect(card).not.toHaveAttribute("data-swiping");
  const second = await frame();

  // A table wider than the card takes the sideways drag itself.
  const wide = card.locator(".agent-table-body");
  await swipe(wide, -120);
  await expect.poll(() => wide.evaluate((element) => element.scrollLeft)).toBeGreaterThan(0);
  await expect(title).toHaveText("Finding two");

  // A drag from the strip the browser navigates history from is the browser's.
  await swipe(title, 120, 12);
  await expect(title).toHaveText("Finding two");

  // The touch that stops a playing card is spent on stopping it.
  await card.getByRole("button", { name: "Play Finding", exact: true }).tap();
  await expect(card).toHaveAttribute("data-playing", "");
  await swipe(title, -120);
  await expect(card).not.toHaveAttribute("data-playing");
  await expect(title).toHaveText("Finding two");

  await swipe(title, -120);
  await expect(title).toHaveText("Finding three");
  await swipe(title, -120);
  await expect(title).toHaveText("Finding three");

  // A finding with no body keeps its size under a held finger, and lands on its neighbour at that one's size.
  await expect(card).not.toHaveAttribute("data-swiping");
  const bare = await frame();
  const back = await fingerOn(title, 150);
  await back("touchStart", 0, 0);
  await back("touchMove", 20, 0);
  await back("touchMove", 100, 0);
  await expect(beside).toHaveText("Finding two");
  expect(await frame()).toEqual(bare);
  // The release slide changes height while the reader stays at the bottom.
  expect(Math.abs(await scrollTop())).toBeLessThanOrEqual(1);
  await holdSlides(page);
  await back("touchEnd", 100, 0);
  expect(Math.abs(await scrollTop())).toBeLessThanOrEqual(1);
  const between = (await frame()).height;
  expect(between).toBeGreaterThan(bare.height + 20);
  expect(between).toBeLessThan(second.height - 20);
  await expect(title).toHaveText("Finding two");
  await releaseSlides(page);
  await expect(title).toHaveText("Finding two");
  await expect(card).not.toHaveAttribute("data-swiping");
  expect((await frame()).height).toBe(second.height);
  expect(Math.abs(await scrollTop())).toBeLessThanOrEqual(1);
  await swipe(title, 120);
  await expect(title).toHaveText("Finding one");
  await expect(row).toHaveAttribute("aria-expanded", "false");
});

// Flake 2026-12-13 01:15 UTC (Windows): https://github.com/kapps/weavie/actions/runs/49048431273/job/150873580962
// The "Finding 1" tap was eaten stopping the fling left by the table-cell drag's back-to-back moves; fingerFrom now
// holds still before it lifts, so no drag flings.
test("a findings card's swipe yields to a table, to another step and to a swipe begun during its slide", async ({
  page,
}) => {
  const find = (id: string, extra: object = {}) =>
    JSON.stringify({ id, title: `Finding ${id}`, ...extra });
  const table = { columns: [{ name: "Name", type: "text" }], rows: [["a"], ["b"]] };
  await startFakeAcpSession(
    page,
    `block-parallel:claude:pinFinding:${find("four")}\n${find("three", { table })}\n${find("two")}\n${find("one")}`,
    "bug/swipe-yields",
  );
  const card = page.locator(".agent-surface .agent-finding");
  const title = card.locator(".agent-finding-title:not([inert])");
  await expect(title).toHaveText("Finding one");
  // One finger from the middle of `from`, dragged `dx` sideways and lifted.
  const drag = async (from: Locator, dx: number): Promise<void> => {
    await from.tap({ trial: true });
    const box = (await from.boundingBox())!;
    const finger = fingerFrom(page, box.x + box.width / 2, box.y + box.height / 2);
    await finger("touchStart", 0, 0);
    for (const part of [0.25, 0.5, 1]) await finger("touchMove", dx * part, 0);
    await finger("touchEnd", dx, 0);
  };

  // A dot pressed while the card slides to the next finding is where the card ends up.
  await holdSlides(page);
  await drag(title, -120);
  await expect(card).toHaveAttribute("data-swiping", "");
  await card.getByRole("button", { name: /^Finding 3:/ }).tap();
  await expect(card).not.toHaveAttribute("data-swiping");
  await expect(title).toHaveText("Finding three");
  await releaseSlides(page);
  await expect(title).toHaveText("Finding three");

  // The dot of the finding being left, pressed during the slide, keeps the card on it.
  await holdSlides(page);
  await drag(title, 120);
  await expect(card).toHaveAttribute("data-swiping", "");
  await card.getByRole("button", { name: /^Finding 3:/ }).tap();
  await expect(card).not.toHaveAttribute("data-swiping");
  await releaseSlides(page);
  await expect(title).toHaveText("Finding three");

  // A table that fits the card still keeps a drag that starts on it, for its own cell selection.
  await drag(card.locator(".agent-table-cell").first(), -120);
  await expect(card).not.toHaveAttribute("data-swiping");
  await expect(title).toHaveText("Finding three");

  // A slide owns the card until it lands: a swipe begun during it is not taken, and the first one lands.
  // Between two findings of one size, so the held slide moves nothing else on the page.
  await card.getByRole("button", { name: /^Finding 1:/ }).tap();
  await expect(title).toHaveText("Finding one");
  await holdSlides(page);
  await drag(title, -120);
  await expect(card).toHaveAttribute("data-swiping", "");
  const during = fingerFrom(page, 195, (await card.boundingBox())!.y + 40);
  await during("touchStart", 0, 0);
  for (const dx of [-30, -60, -120]) await during("touchMove", dx, 0);
  await during("touchEnd", -120, 0);
  // The first slide is still drawing, the finding it left beside the one it landed on.
  await expect(card).toHaveAttribute("data-swiping", "");
  await expect(card.locator(".agent-finding-title[inert]")).toHaveText("Finding one");
  await expect(title).toHaveText("Finding two");
  await releaseSlides(page);
  await expect(card).not.toHaveAttribute("data-swiping");
  await expect(title).toHaveText("Finding two");
});

for (const during of ["drag", "slide"] as const) {
  test(`a finding that arrives during a card's ${during} leaves the swipe alone`, async ({
    page,
    weavie,
  }) => {
    await startFakeAcpSession(page, "Start", "bug/swipe-arrival");
    const surface = page.locator(".agent-surface");
    await expect(surface).toContainText("echo: Start");
    const signal = (name: string): Promise<void> =>
      writeFile(join(sessionWorktrees(weavie.workspace)[0]!, name), "");
    const find = (id: string) => JSON.stringify({ id, title: `Finding ${id}` });
    // The turn reports "one" and "two", and holds "three" until released.
    await signal("hold-block");
    await surface
      .locator("[data-agent-composer] textarea")
      .fill(`block-parallel:claude:pinFinding:${find("three")}\n${find("two")}\n${find("one")}`);
    await surface.getByRole("button", { name: "Run", exact: true }).tap();
    const card = surface.locator(".agent-finding");
    const title = card.locator(".agent-finding-title:not([inert])");
    const beside = card.locator(".agent-finding-title[inert]");
    const dots = card.locator(".agent-finding-dot");
    await expect(dots).toHaveCount(2);
    await expect(title).toHaveText("Finding one");

    const finger = await (async () => {
      await title.tap({ trial: true });
      const box = (await title.boundingBox())!;
      return fingerFrom(page, box.x + box.width / 2, box.y + box.height / 2);
    })();
    const leftward = async (): Promise<void> => {
      await finger("touchStart", 0, 0);
      for (const dx of [-30, -60, -100]) await finger("touchMove", dx, 0);
    };
    if (during === "drag") {
      // A pane that is following shows what arrives under a finger; one that is reading holds it until the lift.
      await surface.getByRole("button", { name: "Jump to Latest" }).tap();
      await leftward();
      await expect(beside).toHaveText("Finding two");
      await signal("release-block");
      await expect(dots).toHaveCount(3);
      await expect(card).toHaveAttribute("data-swiping", "");
      await expect(beside).toHaveText("Finding two");
      await finger("touchEnd", -100, 0);
    } else {
      await holdSlides(page);
      await leftward();
      await finger("touchEnd", -100, 0);
      await expect(title).toHaveText("Finding two");
      await signal("release-block");
      await expect(dots).toHaveCount(3);
      await expect(card).toHaveAttribute("data-swiping", "");
      await expect(beside).toHaveText("Finding one");
      await releaseSlides(page);
    }
    await expect(card).not.toHaveAttribute("data-swiping");
    await expect(title).toHaveText("Finding two");
  });
}

test("the composer sends and interrupts with the keyboard dismissed", async ({ page }) => {
  await startFakeAcpSession(page, "Start", "bug/blurred-send");

  const surface = page.locator(".agent-surface");
  const composer = surface.locator("[data-agent-composer] textarea");
  await expect(surface).toContainText("echo: Start");
  const edges = async (locator: Locator) => {
    const box = (await locator.boundingBox())!;
    return { top: box.y, bottom: box.y + box.height };
  };
  await expect(composer).toHaveValue("");
  expect(await edges(surface.getByRole("button", { name: "Run", exact: true }))).toEqual(
    await edges(surface.locator(".agent-compose-draft")),
  );
  // An iOS tap never moves focus to a button, so the pane stays unfocused; a synthetic click does the same.
  const pressUnfocused = async (name: string): Promise<void> => {
    await composer.evaluate((element) => (element as HTMLTextAreaElement).blur());
    await expect(surface).not.toHaveClass(/\bactive\b/);
    await surface
      .getByRole("button", { name, exact: true })
      .evaluate((element) => (element as HTMLButtonElement).click());
  };

  await composer.fill("hold");
  await pressUnfocused("Run");
  await expect(surface.locator(".agent-working")).toBeVisible();
  await pressUnfocused("Interrupt");
  await expect(surface).toContainText("steered: cancelled");
  await expect(surface.locator(".agent-working")).toHaveCount(0);
});

test("the software keyboard keeps Claude reachable without scrolling the document", async ({
  page,
}) => {
  await page.locator(".session-inbox-row").click();

  const terminal = page.locator('.terminal-surface[data-kind="terminal:claude"]');
  const screen = terminal.locator(".xterm-screen");
  await expect(terminal).toBeVisible();
  await expect(screen).toBeVisible();

  const bounds = await screen.boundingBox();
  if (bounds === null) {
    throw new Error("Missing Claude terminal bounds");
  }
  await page.touchscreen.tap(bounds.x + 40, bounds.y + bounds.height - 24);

  await expect
    .poll(() =>
      terminal
        .locator(".xterm-helper-textarea")
        .evaluate((element) => document.activeElement === element),
    )
    .toBe(true);

  const initialViewport = await page.evaluate(() => ({
    innerHeight: window.innerHeight,
    visualHeight: window.visualViewport?.height,
  }));
  if (initialViewport.visualHeight === undefined) {
    throw new Error("VisualViewport is unavailable");
  }
  const initialRows = await terminalRows(page, "claude");
  await page.evaluate(() => {
    const viewport = window.visualViewport;
    if (viewport === null) {
      throw new Error("VisualViewport is unavailable");
    }
    const spacer = document.createElement("div");
    spacer.style.cssText = "position:absolute;top:0;width:1px;height:1400px";
    document.body.append(spacer);
    document.documentElement.style.overflow = "visible";
    document.body.style.overflow = "visible";
    Object.defineProperties(viewport, {
      height: { configurable: true, value: 500 },
      offsetTop: { configurable: true, value: 24 },
    });
    window.dispatchEvent(new Event("resize"));
    viewport.dispatchEvent(new Event("resize"));
    viewport.dispatchEvent(new Event("scroll"));
    window.scrollTo(0, 280);
    if (window.scrollY !== 280) {
      throw new Error(`Could not simulate the keyboard's document scroll: ${window.scrollY}`);
    }
  });

  await expect
    .poll(() =>
      page.locator(".app").evaluate((app) => {
        const bounds = app.getBoundingClientRect();
        return { bottom: bounds.bottom, height: bounds.height, top: bounds.top };
      }),
    )
    .toEqual({ bottom: 524, height: 500, top: 24 });
  const keyboardGeometry = await page.evaluate(() => {
    const app = document.querySelector(".app")?.getBoundingClientRect();
    const nav = document.querySelector(".mobile-surface-bar")?.getBoundingClientRect();
    const pane = document.querySelector(".pane-area")?.getBoundingClientRect();
    return {
      appBottom: app?.bottom,
      navBottom: nav?.bottom,
      paneBottom: pane?.bottom,
      scrollingElementTop: document.scrollingElement?.scrollTop,
      scrollY: window.scrollY,
    };
  });
  expect(keyboardGeometry.appBottom).toBe(524);
  expect(keyboardGeometry.navBottom).toBe(524);
  expect(keyboardGeometry.paneBottom).toBeLessThan(524);
  expect(keyboardGeometry.scrollingElementTop).toBe(0);
  expect(keyboardGeometry.scrollY).toBe(0);
  await expect.poll(() => terminalRows(page, "claude")).toBeLessThan(initialRows);

  const keyboardRows = await terminalRows(page, "claude");
  await page.evaluate((initial) => {
    const viewport = window.visualViewport;
    if (viewport === null) {
      throw new Error("VisualViewport is unavailable");
    }
    Object.defineProperties(viewport, {
      height: { configurable: true, value: initial.visualHeight },
      offsetTop: { configurable: true, value: 0 },
    });
    window.dispatchEvent(new Event("resize"));
    viewport.dispatchEvent(new Event("resize"));
    viewport.dispatchEvent(new Event("scroll"));
  }, initialViewport);

  await expect
    .poll(() =>
      page.locator(".app").evaluate((app) => {
        const bounds = app.getBoundingClientRect();
        return { bottom: bounds.bottom, height: bounds.height, top: bounds.top };
      }),
    )
    .toEqual({ bottom: initialViewport.innerHeight, height: initialViewport.innerHeight, top: 0 });
  await expect.poll(() => terminalRows(page, "claude")).toBeGreaterThan(keyboardRows);
});

// 2026-08-13: flaked on the macOS shard — https://github.com/Kapps/weavie/actions/runs/31660811208/job/94325711777.
// Root cause: xterm.js's own "contextmenu" listener unconditionally loads the clicked word into the same
// hidden textarea our native paste handling clears (desktop copy-then-paste-over-selection), and defaults
// `rightClickSelectsWord` to on for any Mac-family `navigator.platform` — true on the macOS CI runner's
// Chromium (and real iPad Safari, the actual native-touch-paste device). The shell pane's real PTY prompt
// text sat under the enlarged touch-paste hit target's tap point, so xterm's handler clobbered the textarea
// right after `onNativePasteInput` (TerminalView.tsx) had cleared it — a real product defect, not test
// timing. Fixed in TerminalView.tsx by disabling `rightClickSelectsWord` for native-touch-paste terminals.
// A synthetic regression test that spoofed `navigator.platform` to force this deterministically was tried
// and reverted: it reproduced fine against the sandbox's Linux harness but hung the full 30s timeout on
// both the Windows and macOS shards even after fixing its own prompt-detection race, most likely because
// spoofing the client's reported platform independently of the real OS interferes with the host's real
// platform-specific terminal negotiation (e.g. win32-input-mode) — a confound the sandbox can't reproduce.
// This test below already exercises the real bug end to end and is the regression coverage for it.
test("the terminal cursor exposes native paste in both terminal panes", async ({ page }) => {
  await page.locator(".session-inbox-row").click();
  await pasteThroughNativeTerminalInput(page, "claude", "claude paste");
  await page.getByRole("button", { name: "Shell" }).click();
  await pasteThroughNativeTerminalInput(page, "shell", "shell paste");
});

test("touch scrolling and tapping a mouse-aware Claude prompt send valid input", async ({
  page,
}) => {
  await page.locator(".session-inbox-row").click();
  const terminal = page.locator('.terminal-surface[data-kind="terminal:claude"]');
  const screen = terminal.locator(".xterm-screen");
  await expect(screen).toBeVisible();

  await screen.evaluate(async (element) => {
    const terminal = Object.entries(window.__WEAVIE_TERMINALS__ ?? {}).find(([key]) =>
      key.endsWith(":claude"),
    )?.[1];
    if (terminal === undefined) {
      throw new Error("Missing Claude terminal");
    }
    const input: string[] = [];
    const subscription = terminal.onData((data) => input.push(data));
    Object.assign(element, {
      __weavieTouchInput: { dispose: () => subscription.dispose(), input },
    });
    await new Promise<void>((resolve) => terminal.write("\x1b[?1000h\x1b[?1006h", resolve));
  });

  const bounds = await screen.boundingBox();
  if (bounds === null) {
    throw new Error("Missing Claude terminal bounds");
  }
  const x = bounds.x + bounds.width / 2;
  const startY = bounds.y + bounds.height * 0.65;
  const endY = startY - 60;
  const readInput = (): Promise<string[]> =>
    screen.evaluate((element) => {
      const capture = (
        element as Element & { __weavieTouchInput?: { dispose: () => void; input: string[] } }
      ).__weavieTouchInput;
      if (capture === undefined) {
        throw new Error("Missing terminal input capture");
      }
      return [...capture.input];
    });
  await page.touchscreen.tap(x, startY);

  await expect(terminal.locator(".xterm-helper-textarea")).toBeFocused();
  await expect
    .poll(async () => (await readInput()).map(sgrPayload).filter((data) => data.startsWith("<")))
    .toEqual([expect.stringMatching(/^<0;\d+;\d+M$/), expect.stringMatching(/^<0;\d+;\d+m$/)]);
  await screen.evaluate((element) => {
    const capture = (
      element as Element & { __weavieTouchInput?: { dispose: () => void; input: string[] } }
    ).__weavieTouchInput;
    if (capture === undefined) {
      throw new Error("Missing terminal input capture");
    }
    capture.input.length = 0;
  });

  await dispatchPaneTouch(screen, "touchstart", { x, y: startY });
  await page.evaluate(() => new Promise(requestAnimationFrame));
  await dispatchPaneTouch(screen, "touchmove", { x, y: endY });
  await page.evaluate(() => new Promise(requestAnimationFrame));
  await dispatchPaneTouch(screen, "touchend", { x, y: endY });
  await page.evaluate(
    () => new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve))),
  );

  const scrollInput = await readInput();
  expect(scrollInput.length).toBeGreaterThan(0);
  expect(scrollInput.join("")).not.toContain("NaN");
  expect(scrollInput.every((data) => /^<(64|65);\d+;\d+M$/.test(sgrPayload(data)))).toBe(true);
  await screen.evaluate((element) => {
    const capture = (
      element as Element & { __weavieTouchInput?: { dispose: () => void; input: string[] } }
    ).__weavieTouchInput;
    capture?.dispose();
    delete (element as Element & { __weavieTouchInput?: { dispose: () => void; input: string[] } })
      .__weavieTouchInput;
  });
});

test("Claude Code accepts back swipes beside the screen edge, never on it", async ({ page }) => {
  await page.locator(".session-inbox-row").click();
  const terminal = page.locator('.terminal-surface[data-kind="terminal:claude"]');
  const body = terminal.locator(".xterm-screen");
  await expect(body).toBeVisible();

  await dispatchPaneTouch(body, "touchstart", { x: 100, y: 240 });
  await dispatchPaneTouch(body, "touchmove", { x: 240, y: 240 });
  await dispatchPaneTouch(body, "touchend", { x: 240, y: 240 });
  await expect(terminal).toBeVisible();
  await expect(page.locator(".session-inbox")).toBeHidden();

  await dispatchPaneTouch(body, "touchstart", { x: 16, y: 240 });
  await dispatchPaneTouch(body, "touchmove", { x: 156, y: 240 });
  await dispatchPaneTouch(body, "touchend", { x: 156, y: 240 });
  await expect(terminal).toBeVisible();
  await expect(page.locator(".session-inbox")).toBeHidden();

  await dispatchPaneTouch(body, "touchstart", { x: 48, y: 240 });
  await dispatchPaneTouch(body, "touchmove", { x: 188, y: 240 });
  await dispatchPaneTouch(body, "touchend", { x: 188, y: 240 });
  await expect(page.locator(".session-inbox")).toBeVisible();
});

test.describe("compact session status groups", () => {
  test.use({
    fakeScript: {
      steps: [
        { op: "hook", request: { hook_event_name: "SessionStart", source: "startup" } },
        { op: "mcp", tool: "setSetting", args: { key: "agent.allowAllPermissions", value: false } },
      ],
    },
  });

  test("orders sessions by status and moves them between nonempty groups", async ({
    page,
    weavie,
  }) => {
    test.slow(); // Four real session/worktree creations and their agent launches.
    const inbox = page.locator(".session-inbox");
    const headings = inbox.locator(".session-inbox-group-title");
    const group = (name: string) => inbox.getByRole("region", { name, exact: true });
    const titles = (name: string) => group(name).locator(".session-panel-title");
    const sessions = () => page.getByRole("button", { name: "Sessions", exact: true }).click();
    const create = async (branch: string): Promise<string> => {
      const before = new Set(sessionWorktrees(weavie.workspace));
      await inbox.getByRole("combobox", { name: "Agent provider" }).selectOption("fake-acp");
      await inbox.getByRole("textbox", { name: "Branch for the new session" }).fill(branch);
      await inbox.getByRole("button", { name: "Start", exact: true }).click();
      await expect(inbox).toBeHidden();
      await expect(page.locator("[data-agent-composer]")).toHaveAttribute(
        "data-agent-controls-ready",
        "true",
      );
      const created = sessionWorktrees(weavie.workspace).find((path) => !before.has(path));
      if (created === undefined) throw new Error("No worktree was created");
      return created;
    };
    const surface = page.locator('[data-surface="structured-agent"]');
    const submit = async (prompt: string): Promise<void> => {
      const composer = surface.locator("[data-agent-composer]");
      await composer.locator("textarea").fill(prompt);
      await composer.getByRole("button", { name: "Run", exact: true }).click();
    };

    await expect(headings).toHaveText(["Idle"]);
    await create("feature/status-parked");
    await sessions();
    const parked = inbox.locator(".session-inbox-row", { hasText: "status parked" });
    await parked.getByRole("button", { name: /^Manage / }).click();
    await page.locator(".context-menu-item", { hasText: "Unload session" }).click();
    await expect(titles("Parked")).toHaveText(["status parked"]);

    const firstWorking = await create("feature/status-first");
    await submit("hold");
    await expect(surface.locator(".agent-working")).toBeVisible();
    await sessions();
    await create("feature/status-second");
    await submit("hold");
    await expect(surface.locator(".agent-working")).toBeVisible();
    await sessions();
    await expect(headings).toHaveText(["Working", "Idle", "Parked"]);
    await expect(titles("Working")).toHaveText(["status first", "status second"]);

    await create("feature/status-approval");
    await submit("permission-lifecycle:edit-hold");
    await expect(surface.locator(".agent-entry-request")).toBeVisible();
    await sessions();
    await expect(headings).toHaveText(["Needs you", "Working", "Idle", "Parked"]);
    await expect(titles("Needs you")).toHaveText(["status approval"]);

    const parkedActions = parked.getByRole("button", { name: /^Manage / });
    await parkedActions.focus();
    await writeFile(join(firstWorking, "release-hold"), "");
    await expect(headings).toHaveText(["Needs you", "Working", "Finished", "Idle", "Parked"]);
    await expect(titles("Working")).toHaveText(["status second"]);
    await expect(titles("Finished")).toHaveText(["status first"]);
    await expect(parkedActions).toBeFocused();

    await group("Finished").locator(".session-inbox-open").click();
    await expect(inbox).toBeHidden();
    await sessions();
    await expect(headings).toHaveText(["Needs you", "Working", "Idle", "Parked"]);
    // Idle sessions list the most recently active first.
    await expect(titles("Idle")).toHaveText(["status first", "main"]);

    await parked.getByRole("button", { name: /^Manage / }).click();
    await page.locator(".context-menu-item", { hasText: "Load session" }).click();
    await expect(headings).toHaveText(["Needs you", "Working", "Idle"]);
    // A session that never ran a turn has no last-active time, so it lists last in rail order.
    await expect(titles("Idle")).toHaveText(["status first", "main", "status parked"]);
  });
});

// Touch chrome hides the session rail, so the inbox row is where a session is managed: hold it (the
// stand-in for right-click) or tap its actions button, and the entries are the rail's own command rows.
test("a compact session row manages its session from a hold and its actions button", async ({
  page,
}) => {
  const inbox = page.locator(".session-inbox");
  const row = inbox.locator(".session-inbox-row");
  const idleRow = inbox
    .getByRole("region", { name: "Idle", exact: true })
    .locator(".session-inbox-row");
  const menu = page.locator(".context-menu");
  const manage = row.getByRole("button", { name: /^Manage / });
  const dismissSessionNotice = (text: string) =>
    page
      .locator(".toast", { hasText: text })
      .getByRole("button", { name: "Dismiss", exact: true })
      .click();
  // The startup session moves from Working to Idle, which mounts its row in a different group.
  await expect(idleRow).toBeVisible();

  const touch = touchSession(page);
  const startTouch = async () => {
    await row.scrollIntoViewIfNeeded();
    // Measure for each gesture because scrolling the list can move the touch target.
    const point = await row.evaluate((element) => {
      const bounds = element.getBoundingClientRect();
      const point = { x: bounds.x + 60, y: bounds.y + bounds.height / 2 };
      if (!element.contains(document.elementFromPoint(point.x, point.y))) {
        throw new Error(`Session row touch point is obstructed: ${JSON.stringify(point)}`);
      }
      return point;
    });
    await touch.send("Input.dispatchTouchEvent", { type: "touchStart", touchPoints: [point] });
    return point;
  };
  const hold = async () => {
    const point = await startTouch();
    await expect(menu).toBeVisible();
    return point;
  };

  // A press that drifts is the user scrolling the list, so it must never arm the menu. Only a real wait past
  // the hold deadline can prove "never opens" — an immediate assertion would pass before the timer fires.
  const point = await startTouch();
  for (const dy of [12, 30, 48]) {
    await touch.send("Input.dispatchTouchEvent", {
      type: "touchMove",
      touchPoints: [{ x: point.x, y: point.y - dy }],
    });
  }
  await page.waitForTimeout(800);
  await expect(menu).toHaveCount(0);
  await touch.send("Input.dispatchTouchEvent", { type: "touchEnd", touchPoints: [] });
  await expect(inbox).toBeVisible();

  await hold();
  await touch.send("Input.dispatchTouchEvent", { type: "touchEnd", touchPoints: [] });

  // The click the release synthesizes lands on the menu that just appeared under the finger — it must not
  // run one of its rows, nor fall through to the row and open the session.
  await expect(menu).toBeVisible();
  await expect(page.locator(".confirm-dialog")).toHaveCount(0);
  await expect(inbox).toBeVisible();
  await expect(menu.locator(".context-menu-item > span:first-child")).toHaveText([
    "Rename…",
    "Unload session",
    "Recreate with…",
    "Delete…",
  ]);
  const rowHeights = await menu
    .locator(".context-menu-item")
    .evaluateAll((items) => items.map((item) => item.getBoundingClientRect().height));
  expect(Math.min(...rowHeights)).toBeGreaterThanOrEqual(44);

  await menu.locator(".context-menu-item", { hasText: "Unload session" }).click();
  await expect(row.locator(".session-status")).toHaveClass(/\bstatus-unloaded\b/);
  await dismissSessionNotice("was unloaded");

  // Sliding off the row before lifting cancels the touch, which synthesizes no click at all — so nothing may
  // stay armed to eat the tap that follows.
  const heldPoint = await hold();
  await touch.send("Input.dispatchTouchEvent", {
    type: "touchMove",
    touchPoints: [{ x: heldPoint.x, y: heldPoint.y + 60 }],
  });
  await touch.send("Input.dispatchTouchEvent", { type: "touchEnd", touchPoints: [] });
  await expect(menu.locator(".context-menu-item > span:first-child")).toHaveText([
    "Rename…",
    "Load session",
    "Recreate with…",
    "Delete…",
  ]);
  await menu.locator(".context-menu-item", { hasText: "Load session" }).click();
  await expect(idleRow).toBeVisible();
  await expect(row.locator(".session-status")).not.toHaveClass(/\bstatus-unloaded\b/);
  await dismissSessionNotice("Loaded session");

  // The actions button opens the same command rows and runs them.
  await manage.click();
  await menu.locator(".context-menu-item", { hasText: "Unload session" }).click();
  await expect(row.locator(".session-status")).toHaveClass(/\bstatus-unloaded\b/);
});

// The review scrolls by transform, so the browser can't pan it: a finger drags it through its own scroller.
test("a finger drag scrolls the review from its overview", async ({ page, weavie }) => {
  await Promise.all(
    Array.from({ length: 30 }, (_, index) =>
      writeFile(
        join(weavie.workspace, `added-${index}.txt`),
        Array.from({ length: 30 }, (_, line) => `line ${line}\n`).join(""),
      ),
    ),
  );
  await page.getByRole("button", { name: "Shell", exact: true }).click();
  await page.locator('.terminal-surface[data-kind="terminal:shell"] .footer-branch').click();
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Code");
  const title = page.locator(".session-overview-branch");
  await expect(page.locator(".unified-review-tree")).toContainText("added-29.txt", {
    timeout: 20_000,
  });
  const top = async () => (await title.boundingBox())!.y;
  const before = await top();
  const touch = touchSession(page);
  const finger = (type: string, y: number) =>
    touch.send("Input.dispatchTouchEvent", {
      type,
      touchPoints: type === "touchEnd" ? [] : [{ x: 120, y }],
    });
  // The review takes its own drags, so one down its overview is never a pull for commands.
  await finger("touchStart", before);
  for (const y of [24, 90]) await finger("touchMove", before + y);
  await expect(page.locator(".mobile-command-pull")).toHaveCount(0);
  await finger("touchEnd", before + 90);
  await finger("touchStart", 600);
  for (const y of [560, 500, 400, 300]) await finger("touchMove", y);
  await finger("touchEnd", 300);
  await expect.poll(top).toBeLessThan(before - 250);

  // On code the review alone moves: a drag held still before release scrolls exactly its own length.
  const lineOnScreen = () =>
    page.evaluate(() => {
      const line = [...document.querySelectorAll(".unified-review-diffs .view-line")].find(
        (element) => {
          const rect = element.getBoundingClientRect();
          return rect.top > 200 && rect.bottom < 600;
        },
      );
      return line === undefined ? null : line.getBoundingClientRect().top + 8;
    });
  const heldDrag = async (from: number, distance: number) => {
    await finger("touchStart", from);
    for (const part of [0.1, 0.3, 0.6, 1]) await finger("touchMove", from - distance * part);
    await page.waitForTimeout(300);
    await finger("touchEnd", from - distance);
    await page.waitForTimeout(500);
  };
  while ((await lineOnScreen()) === null) await heldDrag(550, 300);
  const start = (await lineOnScreen())!;
  expect(
    await page.evaluate(
      (y) => document.elementFromPoint(120, y)?.closest(".view-lines") != null,
      start,
    ),
  ).toBe(true);
  const settled = await top();
  await heldDrag(start, 150);
  expect(Math.abs(settled - (await top()) - 150)).toBeLessThan(5);
});

test("WebM video opens inline in the compact editor", async ({ page }) => {
  await page.getByRole("button", { name: "Code", exact: true }).click();
  await page.getByRole("button", { name: "Files" }).click();
  await page.locator(".browser-row", { hasText: "clip.webm" }).click();
  await page
    .locator('.tool-panel[data-tool="files"]')
    .getByRole("button", { name: /^Close/ })
    .click();

  const video = page.locator(".editor-media video");
  await expect(video).toBeVisible();
  await expect(video).toHaveAttribute("src", /\/weavie-media\/clip\.webm\?/);
  await expect(video).toHaveAttribute("playsinline", "");
  await expect(page.getByRole("slider", { name: "Seek" })).toBeVisible();
  await expect(video).toHaveAttribute("preload", "metadata");
  await expect
    .poll(() => video.evaluate((element) => element.readyState))
    .toBeGreaterThanOrEqual(1);
  await expect(page.locator(".editor-media-notice")).toHaveCount(0);
});

// On a phone a quarter turn fills the whole screen in landscape — over the app chrome, uncropped — and pinch zooms
// toward the fingers while one finger pans, at 1× and turned. Turning back returns to the pane.
test.describe("landscape media", () => {
  test.use({ workspaceSeed: landscapeMedia });

  const open = async (page: Page, name: string): Promise<Locator> => {
    await page.getByRole("button", { name: "Code", exact: true }).click();
    await page.getByRole("button", { name: "Files" }).click();
    await page.locator(".browser-row", { hasText: name }).click();
    await page
      .locator('.tool-panel[data-tool="files"]')
      .getByRole("button", { name: /^Close/ })
      .click();
    const pane = page.locator(".editor-media");
    await expect(pane.getByRole("button", { name: "Rotate 90°" })).toBeVisible();
    return pane;
  };

  // Pinches out around a point right of center, then drags one finger; returns the zoom before and after the drag.
  const pinchThenPan = async (page: Page, pane: Locator) => {
    const box = (await pane.boundingBox())!;
    const [cx, cy] = [box.x + box.width / 2, box.y + box.height / 2];
    const touch = touchSession(page);
    const send = (type: string, touchPoints: { x: number; y: number; id: number }[]) =>
      touch.send("Input.dispatchTouchEvent", { type, touchPoints });
    const fingers = (spread: number) => [
      { x: cx + 60 - spread, y: cy, id: 1 },
      { x: cx + 60 + spread, y: cy, id: 2 },
    ];
    await send("touchStart", fingers(20));
    for (const spread of [40, 60, 80]) await send("touchMove", fingers(spread));
    await send("touchEnd", []);
    await expect
      .poll(async () => {
        const { a, b } = await zoomMatrix(pane);
        return Math.hypot(a, b);
      })
      .toBeCloseTo(4, 1);
    const zoomed = await zoomMatrix(pane);
    await send("touchStart", [{ x: cx, y: cy, id: 3 }]);
    for (const step of [10, 30, 60, 90])
      await send("touchMove", [{ x: cx + step, y: cy + step / 2, id: 3 }]);
    await send("touchEnd", []);
    const panned = await zoomMatrix(pane);
    // Straight down is the media's to pan, never a pull for commands.
    await send("touchStart", [{ x: cx, y: cy, id: 4 }]);
    for (const step of [24, 90]) await send("touchMove", [{ x: cx, y: cy + step, id: 4 }]);
    await expect(page.locator(".mobile-command-pull")).toHaveCount(0);
    await send("touchEnd", []);
    return { zoomed, panned };
  };

  test("rotating a video fills the screen in landscape; pinch zooms and one finger pans", async ({
    page,
  }) => {
    const pane = await open(page, "landscape.webm");
    const video = pane.locator("video");
    await expect.poll(() => video.evaluate((element) => element.readyState)).toBeGreaterThan(0);
    const inPane = (await pane.boundingBox())!;
    const viewport = page.viewportSize()!;
    expect(inPane.height).toBeLessThan(viewport.height - 100);

    // At 1× the pinch zooms toward the fingers (off-center), and a drag pans.
    const flat = await pinchThenPan(page, pane);
    expect(flat.zoomed.e).toBeLessThan(-100);
    expect(flat.panned.e - flat.zoomed.e).toBeCloseTo(90, 0);
    expect(flat.panned.f - flat.zoomed.f).toBeCloseTo(45, 0);

    // A quarter turn resets the zoom and covers the whole screen, bottom nav included.
    await pane.getByRole("button", { name: "Rotate 90°" }).click();
    await expect(pane).toHaveClass(/\bfullscreen\b/);
    await expect.poll(() => documentFullscreen(page)).toBe(true);
    await expect(pane).not.toHaveClass(/\bzoomed\b/);
    expect(await pane.boundingBox()).toEqual({ x: 0, y: 0, ...viewport });
    expect(
      await page.evaluate(
        ([x, y]) => document.elementFromPoint(x!, y!)?.closest(".editor-media") !== null,
        [viewport.width / 2, viewport.height - 20],
      ),
    ).toBe(true);
    expect(await renderedFit(pane)).toEqual({
      portrait: true,
      fillsAnAxis: true,
      fitsInside: true,
      natural: false,
    });

    // The turned controls run along the long edge and still play.
    const seek = (await pane.getByRole("slider", { name: "Seek" }).boundingBox())!;
    expect(seek.height).toBeGreaterThan(viewport.height / 2);
    await video.evaluate((element) => element.pause());
    await pane.getByRole("button", { name: "Play" }).click();
    await expect.poll(() => video.evaluate((element) => element.paused)).toBe(false);
    await pane.getByRole("button", { name: "Pause" }).click();

    // Turned, the pinch still zooms toward the fingers and a drag pans in screen space.
    const turned = await pinchThenPan(page, pane);
    expect(turned.panned.e - turned.zoomed.e).toBeCloseTo(90, 0);
    expect(turned.panned.f - turned.zoomed.f).toBeCloseTo(45, 0);

    await pane.getByRole("button", { name: "Rotate 90°" }).click();
    await expect(pane).not.toHaveClass(/\bfullscreen\b/);
    await expect.poll(() => page.evaluate(() => document.fullscreenElement)).toBeNull();
    expect(await pane.boundingBox()).toEqual(inPane);
    expect((await renderedFit(pane)).portrait).toBe(false);
  });

  // iPhone has no element fullscreen: the pane alone must cover the screen, tab bar and bottom nav included.
  test("without element fullscreen, a rotated pane still covers the whole screen", async ({
    page,
  }) => {
    const pane = await open(page, "landscape.png");
    await page.evaluate(() =>
      Object.defineProperty(document, "fullscreenEnabled", { configurable: true, value: false }),
    );
    const viewport = page.viewportSize()!;
    await pane.getByRole("button", { name: "Rotate 90°" }).click();
    await expect(pane).toHaveClass(/\bfullscreen\b/);
    expect(await page.evaluate(() => document.fullscreenElement)).toBeNull();
    expect(await pane.boundingBox()).toEqual({ x: 0, y: 0, ...viewport });
    for (const y of [10, viewport.height / 2, viewport.height - 20]) {
      expect(
        await page.evaluate(
          ([px, py]) => document.elementFromPoint(px!, py!)?.closest(".editor-media") !== null,
          [viewport.width / 2, y],
        ),
      ).toBe(true);
    }
    expect(await renderedFit(pane)).toMatchObject({
      portrait: true,
      fitsInside: true,
      fillsAnAxis: true,
    });
    await pane.getByRole("button", { name: "Rotate 90°" }).click();
    await expect(pane).not.toHaveClass(/\bfullscreen\b/);
  });

  test("a rotated image fills the screen and pans once zoomed", async ({ page }) => {
    const pane = await open(page, "landscape.png");
    await pane.getByRole("button", { name: "Rotate 90°" }).click();
    await expect(pane).toHaveClass(/\bfullscreen\b/);
    expect(await renderedFit(pane)).toMatchObject({
      portrait: true,
      fitsInside: true,
      fillsAnAxis: true,
    });
    const turned = await pinchThenPan(page, pane);
    expect(turned.panned.e - turned.zoomed.e).toBeCloseTo(90, 0);
    expect(turned.panned.f - turned.zoomed.f).toBeCloseTo(45, 0);
  });
});

test("compact session inbox creates, resumes, and switches existing surfaces", async ({ page }) => {
  await expect(page.locator("html")).toHaveAttribute("data-theme-type", "light");
  const inbox = page.locator(".session-inbox");
  const newSessionPrompt = inbox.getByRole("textbox", { name: "Prompt for a new session" });
  await expect(inbox).toBeVisible();
  await expect(inbox.locator(".session-inbox-row")).toHaveCount(1);

  const geometry = await page.evaluate(() => {
    const bounds = (selector: string): DOMRect => {
      const element = document.querySelector(selector);
      if (!(element instanceof HTMLElement)) {
        throw new Error(`Missing ${selector}`);
      }
      return element.getBoundingClientRect();
    };
    const app = bounds(".app");
    const pane = bounds(".pane-area");
    const nav = bounds(".mobile-surface-bar");
    return {
      appBottom: app.bottom,
      navHeight: nav.height,
      paneBottom: pane.bottom,
      navBottom: nav.bottom,
      activeSurface: bounds(".mobile-surface-button.active").toJSON(),
      topEdge: bounds(".mobile-top-edge").toJSON(),
      topEdgeStyle: (({ position, backgroundColor, backgroundClip }) => ({
        position,
        backgroundColor,
        backgroundClip,
      }))(getComputedStyle(document.querySelector(".mobile-top-edge")!)),
      viewportWidth: window.innerWidth,
      navTop: nav.top,
      visualViewportHeight: window.visualViewport?.height,
      viewportHeight: window.innerHeight,
    };
  });
  expect(geometry.visualViewportHeight).toBeLessThan(geometry.viewportHeight);
  expect(geometry.appBottom).toBe(geometry.viewportHeight);
  expect(geometry.navBottom).toBe(geometry.viewportHeight);
  expect(geometry.navHeight).toBe(60);
  // The active surface's highlight runs to the screen's own edges.
  expect(geometry.activeSurface).toMatchObject({ left: 0, bottom: geometry.navBottom, height: 59 });
  // What WebKit needs to drop its status bar blur: a fixed, opaque box over 10px tall across the top edge.
  expect(geometry.topEdge).toMatchObject({ top: 0, left: 0, width: geometry.viewportWidth });
  expect(geometry.topEdge.height).toBeGreaterThan(10);
  expect(geometry.topEdgeStyle).toEqual({
    position: "fixed",
    backgroundColor: expect.stringMatching(/^rgb\(/),
    backgroundClip: "text",
  });
  expect(geometry.paneBottom).toBe(geometry.navTop);

  await newSessionPrompt.fill("Keep this draft");
  await newSessionPrompt.press("Enter");
  await expect(newSessionPrompt).toHaveValue("Keep this draft\n");
  await expect(inbox.locator(".session-inbox-row")).toHaveCount(1);

  await newSessionPrompt.fill("Improve mobile navigation");
  await pasteImage(newSessionPrompt, PNG_B64);
  await expect(inbox.locator(".agent-attachment img")).toBeVisible();
  const provider = inbox.getByRole("combobox", { name: "Agent provider" });
  // The save round-trip that backs the disable can finish inside one DOM-poll interval, so record the
  // transition with an observer armed before the change instead of polling for `toBeDisabled()`.
  const sawDisabled = await watchForDisabled(provider);
  await provider.selectOption("fake-acp");
  await expect.poll(sawDisabled).toBe(true);
  await expect(provider).toBeEnabled();
  await expect(provider).toHaveValue("fake-acp");
  await expect(inbox.getByRole("combobox", { name: "Open with" })).toHaveValue("fake-acp");
  const startButton = inbox.getByRole("button", { name: "Start", exact: true });
  const branch = inbox.getByRole("textbox", { name: "Branch for the new session" });
  await expect(branch).toHaveValue("");
  // A draft this short earns no automatic query, so leaving the prompt is what attempts the name.
  await newSessionPrompt.focus();
  await inbox.getByRole("combobox", { name: "Session location" }).focus();
  await expect(inbox.getByRole("alert")).toHaveText(
    "Branch suggestion failed: Ad-hoc inference is disabled. Type a branch to continue.",
  );
  await branch.fill("bug/mobile-navigation");
  await expect(startButton).toBeEnabled();
  const primaryColors = await semanticButtonColors(page);
  await expect(startButton).toHaveCSS("background-color", primaryColors.background);
  await expect(startButton).toHaveCSS("color", primaryColors.foreground);
  const inboxHistoryLength = await page.evaluate(() => history.length);
  await newSessionPrompt.focus();
  await newSessionPrompt.press("Shift+Enter");

  await expect(inbox).toBeHidden();
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Agent");
  const agentSurface = page.locator(".agent-surface");
  await expect(agentSurface).toBeVisible();
  await expect(agentSurface).toContainText("echo: Improve mobile navigation");
  expect(await page.evaluate(() => history.length)).toBe(inboxHistoryLength + 1);

  const activeComposer = agentSurface.locator("[data-agent-composer] textarea");
  await activeComposer.fill("First line");
  await activeComposer.press("Enter");
  await expect(activeComposer).toHaveValue("First line\n");
  await expect(agentSurface).not.toContainText("echo: First line");
  const runButton = agentSurface.getByRole("button", { name: "Run", exact: true });
  await expect(runButton).toHaveCSS("background-color", primaryColors.background);
  await expect(runButton).toHaveCSS("color", primaryColors.foreground);
  await runButton.click();
  await expect(agentSurface).toContainText("echo: First line");

  const compactChrome = await agentSurface.evaluate((surface) => {
    const composer = surface.querySelector("[data-agent-composer]")?.getBoundingClientRect();
    const header = surface.querySelector(".pane-head")?.getBoundingClientRect();
    return {
      composerHeight: composer?.height ?? Number.POSITIVE_INFINITY,
      hasFooterStatus: surface.querySelector(":scope > .agent-status-line") !== null,
      headerHeight: header?.height ?? Number.POSITIVE_INFINITY,
      statusInHeader: surface.querySelector(".pane-head .agent-status-line") !== null,
    };
  });
  expect(compactChrome.composerHeight).toBeLessThanOrEqual(60);
  expect(compactChrome.headerHeight).toBeLessThanOrEqual(44);
  expect(compactChrome.hasFooterStatus).toBe(false);
  expect(compactChrome.statusInHeader).toBe(true);

  await page.evaluate(() => history.back());
  await expect(inbox).toBeVisible();
  await expect(inbox.locator(".session-inbox-row", { hasText: "mobile navigation" })).toHaveCount(
    1,
  );
  await page.evaluate(() => history.forward());
  await expect(agentSurface).toBeVisible();

  await page.getByRole("button", { name: "Shell" }).click();
  await expect(page.locator(".terminal-surface[data-kind='terminal:shell']")).toBeVisible();

  await page.getByRole("button", { name: "Code" }).click();
  await expect(page.locator(".editor-surface")).toBeVisible();
  await page.getByRole("button", { name: "Files" }).click();
  const fileRow = page.locator(".browser-row", { hasText: "hello.ts" });
  const browserClose = page
    .locator('.tool-panel[data-tool="files"]')
    .getByRole("button", { name: /^Close/ });
  const [fileRowBox, browserCloseBox] = await Promise.all([
    fileRow.boundingBox(),
    browserClose.boundingBox(),
  ]);
  expect(fileRowBox?.height).toBeGreaterThanOrEqual(44);
  expect(browserCloseBox?.width).toBeGreaterThanOrEqual(44);
  expect(browserCloseBox?.height).toBeGreaterThanOrEqual(44);
  await fileRow.click();
  await browserClose.click();
  await expect(page.locator(".monaco-editor")).toBeVisible();

  expect(await page.evaluate(() => history.length)).toBe(inboxHistoryLength + 1);
  await page.evaluate(() => history.back());
  await expect(inbox).toBeVisible();
  await page.evaluate(() => history.forward());
  await expect(page.locator(".editor-surface")).toBeVisible();

  await page.getByRole("button", { name: "Agent" }).click();
  const scrollerMoveAccepted = await agentSurface.evaluate((surface) => {
    const body = surface.querySelector(".agent-body");
    if (!(body instanceof HTMLElement)) {
      throw new Error("Missing agent body");
    }
    const scroller = document.createElement("div");
    scroller.style.cssText = "width:100px;overflow-x:auto";
    scroller.innerHTML = '<div style="width:1000px;height:1px"></div>';
    body.append(scroller);
    const touch = (clientX: number) =>
      new Touch({ identifier: 1, target: scroller, clientX, clientY: 240 });
    scroller.dispatchEvent(
      new TouchEvent("touchstart", {
        bubbles: true,
        touches: [touch(90)],
        targetTouches: [touch(90)],
      }),
    );
    const moveAccepted = scroller.dispatchEvent(
      new TouchEvent("touchmove", {
        bubbles: true,
        cancelable: true,
        touches: [touch(270)],
        targetTouches: [touch(270)],
      }),
    );
    scroller.dispatchEvent(
      new TouchEvent("touchend", { bubbles: true, changedTouches: [touch(270)] }),
    );
    scroller.remove();
    return moveAccepted;
  });
  expect(scrollerMoveAccepted).toBe(true);

  const agentBody = agentSurface.locator(".agent-body");
  await dispatchPaneTouch(agentBody, "touchstart", { x: 300, y: 240 });
  expect(await dispatchPaneTouch(agentBody, "touchmove", { x: 120, y: 240 })).toBe(true);
  await dispatchPaneTouch(agentBody, "touchend", { x: 120, y: 240 });
  await expect(agentSurface).toBeVisible();
  await expect(inbox).toBeHidden();
  await expect(page.locator(".app.mobile-transition")).toHaveCount(0);
  await expect(page.locator(".pane-area")).toHaveCSS("transform", "none");

  await dispatchPaneTouch(agentBody, "touchstart", { x: 80, y: 240 });
  expect(await dispatchPaneTouch(agentBody, "touchmove", { x: 88, y: 243 })).toBe(true);
  await expect(page.locator(".app.mobile-transition")).toHaveCount(0);
  // Upward scroll locks vertical intent; a downward pull at the top opens commands.
  expect(await dispatchPaneTouch(agentBody, "touchmove", { x: 92, y: 180 })).toBe(true);
  expect(await dispatchPaneTouch(agentBody, "touchmove", { x: 220, y: 170 })).toBe(true);
  await dispatchPaneTouch(agentBody, "touchend", { x: 270, y: 170 });
  await expect(agentSurface).toBeVisible();
  await expect(inbox).toBeHidden();
  await expect(page.locator(".app.mobile-transition")).toHaveCount(0);

  await dispatchPaneTouch(activeComposer, "touchstart", { x: 80, y: 240 });
  expect(await dispatchPaneTouch(activeComposer, "touchmove", { x: 220, y: 240 })).toBe(true);
  await dispatchPaneTouch(activeComposer, "touchend", { x: 220, y: 240 });
  await expect(page.locator(".app.mobile-transition")).toHaveCount(0);

  await activeComposer.fill("Open ./hello.ts");
  await agentSurface.getByRole("button", { name: "Run", exact: true }).click();
  const agentFileLink = agentSurface.getByRole("link", { name: "./hello.ts", exact: true }).last();
  await expect(agentFileLink).toBeVisible();
  const beforeFileNavigation = await page.evaluate(() => history.length);
  await agentFileLink.click();
  const editorSurface = page.locator(".editor-surface");
  await expect(editorSurface).toBeVisible();
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Code");
  expect(await page.evaluate(() => history.length)).toBe(beforeFileNavigation + 1);
  expect(
    await page.evaluate(
      () =>
        (
          history.state as {
            __weavieMobileNavigation?: { stack?: unknown };
          }
        ).__weavieMobileNavigation?.stack,
    ),
  ).toEqual(["inbox", "terminal:claude", "editor"]);

  const editorChrome = editorSurface.locator(".editor-tabs");
  await dispatchPaneTouch(editorChrome, "touchstart", { x: 80, y: 240 });
  expect(await dispatchPaneTouch(editorChrome, "touchmove", { x: 120, y: 240 })).toBe(false);
  await expect(agentSurface).toBeVisible();
  await dispatchPaneTouch(editorChrome, "touchend", { x: 120, y: 240 });
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Code");
  await expect(page.locator(".app.mobile-transition")).toHaveCount(0);

  await page.evaluate(() => history.back());
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Agent");
  await page.reload();
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Agent");

  await page.getByRole("button", { name: "Shell" }).click();
  const shellSurface = page.locator(".terminal-surface[data-kind='terminal:shell']");
  await expect(shellSurface).toBeVisible();
  expect(
    await page.evaluate(
      () =>
        (
          history.state as {
            __weavieMobileNavigation?: { stack?: unknown };
          }
        ).__weavieMobileNavigation?.stack,
    ),
  ).toEqual(["inbox", "terminal:claude", "terminal:shell"]);
  await page.goForward();
  await expect(shellSurface).toBeVisible();

  const shellChrome = shellSurface.locator(".shell-tabs");
  await dispatchPaneTouch(shellChrome, "touchstart", { x: 80, y: 240 });
  await dispatchPaneTouch(shellChrome, "touchmove", { x: 220, y: 240 });
  await expect(agentSurface).toBeVisible();
  await dispatchPaneTouch(shellChrome, "touchend", { x: 270, y: 240 });
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Agent");

  await agentFileLink.click();
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Code");

  // WebKit snapshots an entry for its swipe preview as the page leaves it, so a swipe moves history at its
  // start, while the surface it leaves is still on screen, and a cancelled swipe moves it back.
  const navigationStack = () => page.evaluate(() => history.state.__weavieMobileNavigation.stack);
  await dispatchPaneTouch(editorChrome, "touchstart", { x: 80, y: 240 });
  await dispatchPaneTouch(editorChrome, "touchmove", { x: 100, y: 240 });
  await expect(page.locator(".app.mobile-transition")).toHaveCount(1);
  await expect.poll(navigationStack).toEqual(["inbox", "terminal:claude"]);
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Code");
  await dispatchPaneTouch(editorChrome, "touchend", { x: 100, y: 240 });
  await expect.poll(navigationStack).toEqual(["inbox", "terminal:claude", "editor"]);
  await expect(page.locator(".app.mobile-transition")).toHaveCount(0);
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Code");

  // A tap landing while a cancelled swipe's history move is still in flight queues behind it.
  await editorChrome.evaluate((chrome) => {
    const touch = (clientX: number) =>
      new Touch({ identifier: 1, target: chrome, clientX, clientY: 240 });
    const fire = (type: string, clientX: number) =>
      chrome.dispatchEvent(
        new TouchEvent(type, {
          bubbles: true,
          cancelable: true,
          changedTouches: [touch(clientX)],
          touches: type === "touchend" ? [] : [touch(clientX)],
        }),
      );
    fire("touchstart", 80);
    fire("touchmove", 100);
    fire("touchend", 100);
    document.querySelector<HTMLButtonElement>(".mobile-surface-button:nth-child(4)")!.click();
  });
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Shell");
  await expect.poll(navigationStack).toEqual(["inbox", "terminal:claude", "terminal:shell"]);
  await page.evaluate(() => history.back());
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Agent");
  await page.getByRole("button", { name: "Code" }).click();
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Code");

  // The browser navigating mid-swipe — the OS back button — moves history from where the swipe took it,
  // so the transition goes and the surface follows the browser rather than committing a second move.
  await dispatchPaneTouch(editorChrome, "touchstart", { x: 80, y: 240 });
  await dispatchPaneTouch(editorChrome, "touchmove", { x: 220, y: 240 });
  await expect(page.locator(".app.mobile-transition")).toHaveCount(1);
  await page.evaluate(() => history.back());
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Sessions");
  await expect(page.locator(".app.mobile-transition")).toHaveCount(0);
  await dispatchPaneTouch(editorChrome, "touchend", { x: 270, y: 240 });
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Sessions");
  await page.goForward();
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Agent");
  await page.goForward();
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Code");

  await dispatchPaneTouch(editorChrome, "touchstart", { x: 80, y: 240 });
  await dispatchPaneTouch(editorChrome, "touchmove", { x: 220, y: 240 });
  await expect(agentSurface).toBeVisible();
  const layout = page.locator(".layout-root");
  await expect(layout).not.toHaveCSS("transform", "none");
  const draggedRight = (await layout.boundingBox())!.x;
  await dispatchPaneTouch(editorChrome, "touchmove", { x: 120, y: 240 });
  expect((await layout.boundingBox())!.x).toBeLessThan(draggedRight);
  await dispatchPaneTouch(editorChrome, "touchmove", { x: 270, y: 240 });
  await dispatchPaneTouch(editorChrome, "touchend", { x: 270, y: 240 });
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Agent");
  await expect(agentSurface).toBeVisible();

  // A swipe off the screen edge is iOS's own back gesture, which pops the same history Weavie navigates:
  // tracking it here as well left the touch driving two back navigations at once.
  await dispatchPaneTouch(agentBody, "touchstart", { x: 12, y: 240 });
  expect(await dispatchPaneTouch(agentBody, "touchmove", { x: 220, y: 240 })).toBe(true);
  await dispatchPaneTouch(agentBody, "touchend", { x: 270, y: 240 });
  await expect(inbox).toBeHidden();
  await expect(page.locator(".app.mobile-transition")).toHaveCount(0);

  await dispatchPaneTouch(agentBody, "touchstart", { x: 80, y: 240 });
  await dispatchPaneTouch(agentBody, "touchmove", { x: 220, y: 240 });
  await expect(inbox).toBeVisible();
  await dispatchPaneTouch(agentBody, "touchend", { x: 270, y: 240 });
  await expect(inbox).toBeVisible();
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Sessions");

  await expect(inbox.locator(".session-inbox-row")).toHaveCount(2);
  await expect(inbox).toContainText("mobile navigation");
  // WebKit's back gesture skips entries pushed after the gesture ends, so the switch claims its entry in the tap.
  const tapped = await inbox
    .locator(".session-inbox-row:not(.active) .session-inbox-open")
    .evaluate((button) => {
      (button as HTMLButtonElement).click();
      return { length: history.length, state: history.state.__weavieMobileNavigation };
    });
  expect(tapped.state).toEqual({
    hasForward: false,
    reservation: expect.any(Number),
    stack: ["inbox"],
  });
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Agent");
  expect(await page.evaluate(() => history.length)).toBe(tapped.length);
  expect(await page.evaluate(() => history.state.__weavieMobileNavigation)).toEqual({
    hasForward: false,
    reservation: null,
    stack: ["inbox", "terminal:claude"],
  });

  const bar = page.locator(".mobile-surface-bar");
  // The bar swipes both ways and reaches both screen edges, which the browser navigates history from.
  for (const edge of [12, 378]) {
    await bar.dispatchEvent("pointerdown", {
      clientX: edge,
      clientY: 20,
      pointerId: 0,
      pointerType: "touch",
    });
    await bar.dispatchEvent("pointermove", {
      clientX: 195,
      clientY: 20,
      pointerId: 0,
      pointerType: "touch",
    });
    await bar.dispatchEvent("pointerup", {
      clientX: 195,
      clientY: 20,
      pointerId: 0,
      pointerType: "touch",
    });
    await expect(page.locator(".app.mobile-transition")).toHaveCount(0);
    await expect(page.locator(".mobile-surface-button.active")).toHaveText("Agent");
  }

  // Two fingers resting apart are no swipe when the first lifts.
  const fingers = touchSession(page);
  const barBox = (await bar.boundingBox())!;
  const rest = (x: number, id: number) => ({ x, y: barBox.y + barBox.height / 2, id });
  for (const [type, touchPoints] of [
    ["touchStart", [rest(100, 0)]],
    ["touchStart", [rest(100, 0), rest(250, 1)]],
    // A touchEnd that lists a finger lifts that one: the first finger goes first.
    ["touchEnd", [rest(100, 0)]],
    ["touchEnd", [rest(250, 1)]],
  ] as const)
    await fingers.send("Input.dispatchTouchEvent", { type, touchPoints: [...touchPoints] });
  await expect(page.locator(".app.mobile-transition")).toHaveCount(0);
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Agent");

  await bar.dispatchEvent("pointerdown", {
    clientX: 300,
    clientY: 20,
    pointerId: 0,
    pointerType: "touch",
  });
  await bar.dispatchEvent("pointermove", {
    clientX: 220,
    clientY: 20,
    pointerId: 0,
    pointerType: "touch",
  });
  await expect(editorSurface).toBeVisible();
  await expect(layout).not.toHaveCSS("transform", "none");
  const draggedLeft = (await layout.boundingBox())!.x;
  await bar.dispatchEvent("pointermove", {
    clientX: 290,
    clientY: 20,
    pointerId: 0,
    pointerType: "touch",
  });
  expect((await layout.boundingBox())!.x).toBeGreaterThan(draggedLeft);
  await bar.dispatchEvent("pointerup", {
    clientX: 120,
    clientY: 20,
    pointerId: 0,
    pointerType: "touch",
  });
  await expect(page.locator(".mobile-surface-button.active")).toHaveText("Code");
  await expect(bar).toBeFocused();

  await page.getByRole("button", { name: "Sessions" }).click();
  await inbox.locator(".session-inbox-row", { hasText: "mobile navigation" }).click();
  await expect(agentSurface).toBeVisible();

  await agentSurface.evaluate((element) => {
    (window as Window & { __breakpointProof?: Element }).__breakpointProof = element;
  });

  const horizontalContainment = await agentSurface.evaluate((surface) => {
    const body = surface.querySelector(".agent-body");
    const pane = surface.closest(".pane-area");
    if (!(body instanceof HTMLElement) || !(pane instanceof HTMLElement)) {
      throw new Error("Missing agent scroll containers");
    }
    const wide = document.createElement("div");
    wide.style.width = "1600px";
    wide.style.height = "1px";
    body.append(wide);
    const result = {
      bodyOverflowX: getComputedStyle(body).overflowX,
      documentContained: document.documentElement.scrollWidth === window.innerWidth,
      paneContained: pane.scrollWidth === pane.clientWidth,
    };
    wide.remove();
    return result;
  });
  expect(horizontalContainment.bodyOverflowX).toBe("hidden");
  expect(horizontalContainment.documentContained).toBe(true);
  expect(horizontalContainment.paneContained).toBe(true);

  await page.setViewportSize({ width: 900, height: 844 });
  await expect(page.locator(".session-rail")).toBeVisible();
  await page.setViewportSize({ width: 390, height: 844 });
  await page.getByRole("button", { name: "Agent" }).click();
  expect(
    await agentSurface.evaluate(
      (element) =>
        (window as Window & { __breakpointProof?: Element }).__breakpointProof === element,
    ),
  ).toBe(true);
});

async function semanticButtonColors(
  page: import("@playwright/test").Page,
): Promise<{ background: string; foreground: string }> {
  return page.evaluate(() => {
    const probe = document.createElement("span");
    probe.style.background = "var(--weavie-button-background)";
    probe.style.color = "var(--weavie-button-foreground)";
    document.body.append(probe);
    const style = getComputedStyle(probe);
    const colors = { background: style.backgroundColor, foreground: style.color };
    probe.remove();
    return colors;
  });
}
