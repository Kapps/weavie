import { writeFile } from "node:fs/promises";
import { type CDPSession, expect, type Page } from "@playwright/test";
import { initWebSocketCodec } from "../../src/messaging/websocket-codec";
import { dismissAutomaticInferenceOffer } from "./actions";
import { type FakeInference, fakeClaudeBuilt } from "./fake-claude";
import { test as base } from "./network-fixtures";
import { fakeAcpProgram, programExists } from "./test-programs";
import { headlessBuilt, launchHeadless, type WeavieHost, type WorkspaceSeed } from "./weavie-host";
import { launchRemote, runnerBuilt } from "./weavie-runner";

// Per-test options. `fakeScript` (set via test.use) seeds the fake claude before the host boots, so MCP/
// hook-driven journeys have their script in place when the claude pane launches. Wrapped in an object
// because Playwright mangles a bare top-level array option value into [value, config].
type WeavieOptions = {
  workspaceSeed: WorkspaceSeed | null;
  fakeScript: { steps: import("./fake-claude").FakeStep[] } | null;
  inference: FakeInference;
  automaticInference: boolean;
  // False boots with first-run setup pending, so Getting Started opens over the workspace.
  setupCompleted: boolean;
  markdownView: "preview" | "source";
  /** `all` unless a spec is about the line a turn's work folds into. */
  progressDisplay: "all" | "folded";
  /** Folds a workflow run's finished stages; off for specs that assert on a stage's rows after it finishes. */
  foldWorkflowStages: boolean;
  /** Files past the ones on screen a resting review mounts; 0 for specs that assert which files are mounted. */
  reviewScreensAhead: number;
  dismissInferenceOffer: boolean;
  dismissStartupTip: boolean;
  // Set via test.use to run page setup (e.g. addInitScript recorders) BEFORE the fixture's first
  // navigation — a test-body addInitScript would need a second full app boot (reload) to apply. Wrapped
  // in an object because Playwright special-cases bare function/array option values.
  preNavigate: { run: (page: import("@playwright/test").Page) => Promise<void> } | null;
  // Set via test.use to boot the Open-PR scenario: a base+head git workspace and a stubbed PR provider.
  prScenario: boolean;
  // Set via test.use to stub the source connector with a canned Notion doc (WEAVIE_FAKE_NOTION), so a
  // notion.so open-target fetches + renders it deterministically. `truncated` shows the incomplete banner;
  // `rejectEdits` makes every source-save-edit conflict (the stale-edit UX); the hold options expose explicit
  // entered/release files so tests can pause an operation without wall-clock races. Null in normal use.
  notionDoc: {
    title: string;
    markdown: string;
    editedTime?: string;
    truncated?: boolean;
    rejectEdits?: boolean;
    holdFetchAt?: number;
    holdEdit?: boolean;
  } | null;
};

type WeavieFixtures = {
  weavie: WeavieHost;
};

// Transport is the project name: `headless` (browser → WSS → Weavie.Headless) or `remote` (browser → WSS
// → Weavie.Runner → spawned worker). The same journey runs on either; see the coverage matrix in
// docs/specs/integration-testing-strategy.md.
// `weavie` is an auto fixture: every functional test boots a host and navigates the page, whether or not it
// destructures the handle. Tests that need the host (workspace path, log) just add `weavie` to their args.
// Chromium scopes touch emulation to the DevTools session that set it, and the context-level `hasTouch`
// send at page init can land without taking effect — a macOS CI run emulated the viewport but left the
// pointer fine, silently disabling every touch path the mobile project exercises. Owning it here, on a
// session held open for the test, makes the capability a precondition instead of an assumption. It's also
// the only session a test may dispatch raw touch input on — see `touchSession` below.
const touchSessions = new WeakMap<Page, CDPSession>();

/** Arms touch emulation on a touch-capable `page`; its raw touch input then goes through `touchSession`. */
export async function establishTouchEmulation(page: Page): Promise<void> {
  // Never detached: the emulation lasts only as long as the session that set it.
  const session = await page.context().newCDPSession(page);
  await session.send("Emulation.setTouchEmulationEnabled", { enabled: true, maxTouchPoints: 1 });
  await expect
    .poll(() => page.evaluate(() => matchMedia("(pointer: coarse)").matches), {
      message: "touch emulation must expose a coarse pointer",
    })
    .toBe(true);
  touchSessions.set(page, session);
}

// The one CDP session with touch emulation armed for `page` — the session a test must dispatch
// `Input.dispatchTouchEvent` on for a gesture no plain `TouchEvent`/`PointerEvent` dispatch can produce
// (e.g. one relying on the browser's own click-after-tap synthesis). A second, independently-opened CDP
// session attached to the same target went silently inert for `Input.dispatchTouchEvent` on windows-latest
// CI while this session held the target's touch emulation — see mobile.spec.ts's hold() for the flake this
// traces back to.
export function touchSession(page: Page): CDPSession {
  const session = touchSessions.get(page);
  if (session === undefined) {
    throw new Error("no touch session for this page — is the project's `hasTouch` option set?");
  }
  return session;
}

export const test = base.extend<WeavieOptions & WeavieFixtures>({
  workspaceSeed: [null, { option: true }],
  fakeScript: [null, { option: true }],
  inference: ["disabled", { option: true }],
  automaticInference: [false, { option: true }],
  setupCompleted: [true, { option: true }],
  markdownView: ["source", { option: true }],
  progressDisplay: ["all", { option: true }],
  foldWorkflowStages: [true, { option: true }],
  reviewScreensAhead: [3, { option: true }],
  dismissInferenceOffer: [true, { option: true }],
  dismissStartupTip: [true, { option: true }],
  preNavigate: [null, { option: true }],
  prScenario: [false, { option: true }],
  notionDoc: [null, { option: true }],
  weavie: [
    async (
      {
        page,
        fakeScript,
        workspaceSeed,
        inference,
        automaticInference,
        setupCompleted,
        markdownView,
        progressDisplay,
        foldWorkflowStages,
        reviewScreensAhead,
        dismissInferenceOffer,
        dismissStartupTip,
        preNavigate,
        prScenario,
        notionDoc,
      },
      use,
      testInfo,
    ) => {
      await initWebSocketCodec();
      const remote = testInfo.project.name === "remote";
      // Fail LOUDLY when a prerequisite host isn't built — never silently skip, which hides a broken build
      // (e.g. a failed `dotnet build`) as a green-looking run. A missing host is a setup error, not a pass.
      if (!headlessBuilt()) {
        throw new Error("Weavie.Headless not built — run: dotnet build src/Weavie.Headless");
      }
      if (!fakeClaudeBuilt()) {
        throw new Error("Weavie.FakeClaude not built — run: dotnet build tools/Weavie.FakeClaude");
      }
      if (!programExists(fakeAcpProgram)) {
        throw new Error("Weavie.FakeAcp not built — run: dotnet build tools/Weavie.FakeAcp");
      }
      if (remote && !runnerBuilt()) {
        throw new Error("Weavie.Runner not built — run: dotnet build src/Weavie.Runner");
      }

      const host = await (remote ? launchRemote : launchHeadless)({
        fakeScript: fakeScript?.steps ?? null,
        workspaceSeed,
        inference,
        automaticInference,
        setupCompleted,
        markdownView,
        progressDisplay,
        foldWorkflowStages,
        reviewScreensAhead,
        pr: prScenario,
        notionDoc: notionDoc ?? undefined,
      });
      // Collect the page's console errors for the failure dump: a browser-side error that disrupts boot
      // (e.g. a Windows `net::ERR_NO_BUFFER_SPACE` resource-load failure) is invisible in the screenshot
      // but is the first thing needed to root-cause an editor/diff render timeout.
      const consoleErrors: string[] = [];
      page.on("console", (msg) => {
        // Errors only: a browser-level failure (a failed resource load, an uncaught exception) is the signal.
        // Warnings are dropped — the WebGL "GPU stall" perf warnings would bury it.
        if (msg.type() === "error") {
          consoleErrors.push(`[error] ${msg.text()}`);
        }
      });
      page.on("pageerror", (err) => consoleErrors.push(`[pageerror] ${String(err)}`));
      // Preserve failed loads across navigations so a boot reload cannot hide a broken request.
      const blockedLoads: string[] = [];
      page.on("requestfailed", (request) => {
        const kind = request.resourceType();
        if (kind !== "stylesheet" && kind !== "script" && kind !== "document") {
          return;
        }
        const failure = `${kind} ${request.url()} — ${request.failure()?.errorText ?? "failed"}`;
        blockedLoads.push(failure);
        consoleErrors.push(`[requestfailed] ${failure}`);
      });
      const dumpDiagnostics = async (): Promise<void> => {
        const layout = await page
          .evaluate(() => {
            const rect = (selector: string): string => {
              try {
                const element = document.querySelector(selector);
                if (element === null) {
                  return "absent";
                }
                const bounds = element.getBoundingClientRect();
                return `${Math.round(bounds.width)}x${Math.round(bounds.height)}`;
              } catch {
                return "selector-error";
              }
            };
            return JSON.stringify(
              {
                inner: `${window.innerWidth}x${window.innerHeight}`,
                dpr: window.devicePixelRatio,
                visualViewport: window.visualViewport
                  ? `${Math.round(window.visualViewport.width)}x${Math.round(window.visualViewport.height)} scale=${window.visualViewport.scale}`
                  : "absent",
                html: rect("html"),
                body: rect("body"),
                app: rect(".app"),
                appBody: rect(".app-body"),
                layoutRoot: rect(".layout-root"),
                editorPaneSlot: rect(".layout-root > .pane-slot:has(.editor-surface)"),
                editorSurface: rect(".editor-surface"),
                editorPane: rect(".editor-surface .editor-pane"),
                editor: rect(".editor-surface .editor"),
                monaco: rect(".editor-surface .monaco-editor"),
                // A healthy rect with only one line rendered means the viewport recovered but the render
                // didn't — read scrollTop against contentHeight to see whether it's parked past the end.
                monacoViewportHeight: window.__WEAVIE_EDITOR__?.getLayoutInfo().height ?? null,
                // The offset the rects can't show: a viewport that recovers from the 5px clamp keeps the
                // scroll the collapse left behind, so it renders the file's tail (often one blank line).
                scrollTop: window.__WEAVIE_EDITOR__?.getScrollTop() ?? null,
                contentHeight: window.__WEAVIE_EDITOR__?.getContentHeight() ?? null,
                modelLineCount: window.__WEAVIE_EDITOR__?.getModel()?.getLineCount() ?? null,
                renderedLines: [...document.querySelectorAll(".view-line")].map((line) =>
                  (line.textContent ?? "").replace(/\s+/g, " "),
                ),
                review: window.__WEAVIE_REVIEW__ ?? null,
              },
              null,
              2,
            );
          })
          .catch((error) => `layout probe failed: ${error}`);
        for (const [name, content] of [
          ["weavie-host.log", host.log()],
          ["fake-claude.log", host.fakeLog()],
          ["viewport-layout.json", layout],
          ["console-errors.txt", consoleErrors.join("\n") || "(none)"],
        ] as const) {
          const path = testInfo.outputPath(name);
          await writeFile(path, content);
          await testInfo.attach(name, { path, contentType: "text/plain" });
        }
      };
      const teardown = async (): Promise<void> => {
        const failures: unknown[] = [];
        try {
          if (!page.isClosed()) {
            await page.close();
          }
        } catch (error) {
          failures.push(error);
        }
        try {
          await host.stop();
        } catch (error) {
          failures.push(error);
        }
        if (failures.length === 1) {
          throw failures[0];
        }
        if (failures.length > 1) {
          throw new AggregateError(failures, "Page and host teardown both failed.");
        }
      };
      const collectFailure = async (
        failures: unknown[],
        operation: () => Promise<void>,
      ): Promise<void> => {
        try {
          await operation();
        } catch (error) {
          failures.push(error);
        }
      };
      const throwFailures = (failures: unknown[], message: string): void => {
        if (failures.length === 1) {
          throw failures[0];
        }
        if (failures.length > 1) {
          throw new AggregateError(failures, message);
        }
      };

      try {
        if (dismissStartupTip) {
          await page.addInitScript(() => {
            const dismiss = (): boolean => {
              const toast = [...document.querySelectorAll<HTMLElement>(".toast")].find((element) =>
                element.textContent?.includes("Tip:"),
              );
              const button = toast?.querySelector<HTMLButtonElement>(".toast-close");
              button?.click();
              return button !== undefined;
            };
            const observe = (): void => {
              if (dismiss()) {
                return;
              }
              const observer = new MutationObserver(() => {
                if (dismiss()) {
                  observer.disconnect();
                }
              });
              observer.observe(document.documentElement, { childList: true, subtree: true });
            };
            if (document.documentElement === null) {
              document.addEventListener("DOMContentLoaded", observe, { once: true });
            } else {
              observe();
            }
          });
        }
        if (preNavigate !== null) {
          await preNavigate.run(page);
        }
        const connect = await page.request.post(host.url, {
          form: { token: host.token },
          maxRedirects: 0,
        });
        if (connect.status() !== 302) {
          throw new Error(`workspace connect failed (${connect.status()})`);
        }
        await page.goto(host.url, { waitUntil: "domcontentloaded" });
        // The app removes the splash element once it has booted (layout + first session). Its
        // disappearance is the "app is interactive" signal — not a fixed sleep.
        await expect(page.locator("#splash")).toHaveCount(0, { timeout: 40_000 });
        if (test.info().project.use.hasTouch === true) await establishTouchEmulation(page);
        if (blockedLoads.length > 0) {
          throw new Error(`the page booted without ${blockedLoads.join("; ")}`);
        }
        if (dismissInferenceOffer && !automaticInference && setupCompleted) {
          await dismissAutomaticInferenceOffer(page);
        }
      } catch (error) {
        // Playwright records setup failures only after the fixture unwinds, so testInfo still says "passed" here.
        const failures = [error];
        await collectFailure(failures, dumpDiagnostics);
        await collectFailure(failures, teardown);
        throwFailures(failures, "App setup, diagnostics, or teardown failed.");
      }

      const failures: unknown[] = [];
      try {
        await use(host);
      } catch (error) {
        failures.push(error);
      }
      const uiFailure = host
        .log()
        .split("\n")
        .find((line) => line.includes("[ui] dispatched action failed:"));
      if (uiFailure !== undefined) {
        failures.push(new Error(`The host reported a failed UI action: ${uiFailure}`));
      }
      if (failures.length > 0 || testInfo.status !== testInfo.expectedStatus) {
        await collectFailure(failures, dumpDiagnostics);
      }
      await collectFailure(failures, teardown);
      throwFailures(failures, "Test, diagnostics, or teardown failed.");
    },
    { auto: true },
  ],
});

export { expect };
