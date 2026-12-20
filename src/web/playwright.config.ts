import { defineConfig, devices } from "@playwright/test";

// E2E tests for the web app. Four projects:
//   chromium  — the original bridge-transport specs (mock host + a real headless `ready` round-trip).
//   headless  — full-stack functional journeys against a real Weavie.Headless with a stubbed claude.
//   remote    — the transport-sensitive subset, run against Weavie.Runner (browser → WSS → worker).
//   mobile    — the compact-shell journey at a phone viewport, over the same headless harness.
// Transport is a harness parameter, not a duplicated suite: the full functional suite runs on `headless`,
// and only @cross / @remote tests also run on `remote`. See docs/specs/integration-testing-strategy.md.
// `pnpm run e2e` builds dist first; CI builds it before the C# host and runs `e2e:ci`.
// Every test is fully self-isolated — its own mkdtemp HOME, throwaway git workspace, and OS-assigned port.
// The suite is deliberately serialized because each worker owns a browser plus up to three dotnet processes;
// competing workers make measured paint and full-stack timing assertions describe scheduler contention.
export default defineConfig({
  testDir: "./e2e",
  // Owns the run's temp root and fails the run when a test leaves anything in it.
  globalSetup: "./e2e/harness/temp-root.ts",
  fullyParallel: true,
  // Each worker owns a browser plus up to three dotnet processes. Serial execution gives measured paint and
  // full-stack timing assertions the runner instead of letting another browser deschedule them mid-sample.
  workers: 1,
  forbidOnly: Boolean(process.env.CI),
  // A failed action must remain a failure; see docs/specs/e2e-flake-policy.md.
  retries: 0,
  // The `weavie` auto fixture (harness/fixtures.ts) budgets up to 40s for the host to boot and the splash
  // to clear — genuine dotnet-host + browser spawn latency, worse on the slower hosted Windows/macOS
  // runners. Playwright's 30s default per-test timeout is shorter than that budget, so on those runners
  // ANY test (not just the heavyweight PR ones already marked test.slow()) can get killed mid-boot before
  // its own body ever runs. Raise the ceiling there so the fixture's stated boot budget is actually
  // reachable; Linux keeps the default since cold boots there land in 2-6s.
  timeout: process.platform === "linux" ? 30_000 : 60_000,
  reporter: process.env.CI ? [["list"], ["blob"]] : "list",
  // A weavie e2e assertion often waits on a full-stack round-trip (host + fake-claude + hook bridge + MCP +
  // render), not a DOM tick, so the 5s Playwright default is too tight even uncontended (a whole test runs
  // 2-6s cold). This ceiling is for that genuine pipeline latency, not to paper over contention — with peak
  // concurrency capped above, tests land far inside it. Same Windows/macOS-vs-Linux split as `timeout` above,
  // for the same reason: those hosted runners measurably slow down over a long serial run (workers: 1 means
  // no contention from our own tests, so this is runner-side, not something more concurrency would fix).
  // Seen twice on windows-latest, always a full-stack round-trip near the tail of the ~176-test run, both
  // unrelated to the PR that surfaced them: 2026-07-25 20:22 UTC, agent-composer.spec.ts's "ready" wait
  // (https://github.com/Kapps/weavie/actions/runs/30172909228/job/89716872651, fixed in mock-host.ts's own
  // timeout — that one isn't gated by this `expect.timeout`); and 2026-07-26 03:25 UTC, diff-review.spec.ts's
  // omnibar-row wait (https://github.com/Kapps/weavie/actions/runs/30185766515/job/89750062772), fixed here.
  expect: { timeout: process.platform === "linux" ? 15_000 : 30_000 },
  use: {
    headless: true,
    // Per-action DOM snapshots add ~25% to the suite; a failure's DOM is one traced local rerun away.
    trace: { mode: "retain-on-failure", snapshots: false },
    // Same override capture.mjs honors: run on a preinstalled Chromium (e.g. a sandbox's /opt/pw-browsers)
    // instead of the version-pinned download. Unset in normal use.
    launchOptions: { executablePath: process.env.WEAVIE_CHROMIUM || undefined },
  },
  projects: [
    {
      name: "chromium",
      testMatch: [
        "agent-code-copy.spec.ts",
        "agent-finding-scroll.spec.ts",
        "agent-markdown-links.spec.ts",
        "agent-roles.spec.ts",
        "agent-pane-render-budget.spec.ts",
        "agent-scroll-smoothness.spec.ts",
        "agent-scroll-streaming.spec.ts",
        "agent-side-conversation.spec.ts",
        "bridge.spec.ts",
        "desktop-update-routing.spec.ts",
        "desktop-update-controls.spec.ts",
        "desktop-restart-review.spec.ts",
        "headless-host.spec.ts",
        "host-startup.spec.ts",
        "native-bridge.spec.ts",
        "middle-click-autoscroll.spec.ts",
        "new-session-paste.spec.ts",
        "new-session-workflow-field.spec.ts",
        "paired-device-settings.spec.ts",
        "agent-composer.spec.ts",
        "runner-connect.spec.ts",
        "session-switch-performance.spec.ts",
        "process-tree.spec.ts",
        "titlebar.spec.ts",
      ],
      use: { ...devices["Desktop Chrome"] },
    },
    // No device preset: its canonical userAgent says "Windows", which flips Monaco/vscode to backslash
    // fs paths and breaks file opens against the Linux host. Use the browser's native (Linux) UA.
    {
      name: "headless",
      testDir: "./e2e/functional",
      testIgnore: "mobile.spec.ts",
      grepInvert: /@remote/,
      use: { viewport: { width: 1280, height: 800 } },
    },
    {
      name: "remote",
      testDir: "./e2e/functional",
      grep: /@cross|@remote/,
      use: { viewport: { width: 1280, height: 800 } },
    },
    {
      name: "mobile",
      testDir: "./e2e/functional",
      testMatch: "mobile.spec.ts",
      use: { viewport: { width: 390, height: 844 }, hasTouch: true },
    },
  ],
});
