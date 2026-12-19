import { fileURLToPath } from "node:url";
import { expect, type Page } from "@playwright/test";
import type { DesktopUpdateStatus } from "../src/chrome/desktop-update-store";
import {
  DESKTOP_BUILD,
  desktopUpdateCommands,
  readyDesktopUpdate,
} from "./harness/desktop-updates";
import { test } from "./harness/network-fixtures";
import { MockHost, mockSession } from "./mock-host";

const distDir = fileURLToPath(new URL("../dist", import.meta.url));
const releasePage = "https://github.com/Kapps/weavie/releases";
const fixture = test.extend<{ desktop: DesktopFixture }>({
  desktop: async ({ page }, use) => {
    const desktop = await DesktopFixture.create(page);
    try {
      await use(desktop);
    } finally {
      await desktop.host.close();
    }
  },
});

class DesktopFixture {
  private status = readyDesktopUpdate;

  get trigger() {
    return this.page.locator(".desktop-update-trigger");
  }

  get panel() {
    return this.page.getByRole("dialog", { name: "Desktop updates", exact: true });
  }

  private constructor(
    readonly page: Page,
    readonly host: MockHost,
  ) {
    host.onHost("request", "desktopUpdates", "status", (request) =>
      host.respond(request, this.status),
    );
  }

  static async create(page: Page): Promise<DesktopFixture> {
    const check = { ...desktopUpdateCommands.check, keys: ["ctrl+alt+u"] };
    const host = await MockHost.start({
      distDir,
      buildNumber: DESKTOP_BUILD,
      sessions: [mockSession("local", "workspace", "acp")],
      commandCatalog: {
        commands: [
          check,
          ...Object.values(desktopUpdateCommands).filter((command) => command.id !== check.id),
        ],
        keybindings: [{ key: "ctrl+alt+u", command: check.id }],
      },
    });
    return new DesktopFixture(page, host);
  }

  async start(status: DesktopUpdateStatus, welcome = false): Promise<void> {
    this.status = status;
    await this.page.addInitScript(
      ({ status, welcome, version }) => {
        window.__WEAVIE_DESKTOP_UPDATES__ = status;
        const chrome: WeavieWindowChrome = {
          menus: true,
          caption: "region",
          resizeHandles: false,
          barHeight: null,
          controls: { start: [], end: ["minimize", "maximize-toggle", "close"] },
          inset: { start: 0, end: 0 },
        };
        if (welcome) {
          window.__WEAVIE_WELCOME__ = { chrome, recents: [], setupCompleted: true };
        } else {
          window.__WEAVIE_SHELL__ = {
            platform: "linux",
            chrome,
            workspaceLabel: "workspace",
            recents: [],
            buildNumber: version,
          };
        }
      },
      { status, welcome, version: DESKTOP_BUILD },
    );
    await this.page.goto(this.host.pageUrl(welcome ? "/welcome.html" : "/"), {
      waitUntil: "domcontentloaded",
    });
    if (!welcome) await this.host.waitUntilEstablished();
    await expect(this.trigger).toBeVisible();
  }

  change(next: Partial<DesktopUpdateStatus>): DesktopUpdateStatus {
    this.status = { ...this.status, ...next };
    this.host.publishHost("desktopUpdates", "changed", this.status);
    return this.status;
  }

  async open(): Promise<void> {
    await this.trigger.click();
    await expect(this.panel).toBeVisible();
  }
}

fixture(
  "Off checks, downloads and requests an exact install without changing mode",
  async ({ page, desktop }) => {
    const host = desktop.host;
    let releaseCheck = false;
    host.onHost("request", "desktopUpdates", "check", (request) => {
      releaseCheck = true;
      host.respond(
        request,
        desktop.change({ phase: "Available", eligibleBuild: 106, newestBuild: 106 }),
      );
    });
    host.onHost("request", "desktopUpdates", "download", (request) => {
      expect(releaseCheck).toBe(true);
      host.respond(request, desktop.change({ readyToInstall: readyDesktopUpdate.readyToInstall }));
    });
    host.onHost("request", "desktopUpdates", "requestRestart", (request) =>
      host.respond(request, {}),
    );

    await desktop.start({
      ...readyDesktopUpdate,
      mode: "Off",
      phase: "Idle",
      eligibleBuild: null,
      newestBuild: null,
      readyToInstall: null,
    });
    await desktop.trigger.focus();
    await desktop.trigger.press("Enter");
    const check = desktop.panel.getByRole("button", { name: "Check for Updates" });
    await expect(check).toBeFocused();
    await expect(check).toHaveAttribute("title", "Check for Updates (Ctrl+Alt+U)");
    host.publishHost("commands", "catalog", {
      commands: Object.values(desktopUpdateCommands).map((command) =>
        command.id === desktopUpdateCommands.check.id
          ? { ...command, keys: ["ctrl+alt+k"] }
          : command,
      ),
      keybindings: [{ key: "ctrl+alt+k", command: desktopUpdateCommands.check.id }],
    });
    await expect(check).toHaveAttribute("title", "Check for Updates (Ctrl+Alt+K)");
    await check.press("Escape");
    await expect(desktop.panel).toBeHidden();
    await expect(desktop.trigger).toBeFocused();

    await desktop.open();
    await check.click();
    await expect(desktop.panel.getByRole("status")).toContainText("Build 106 available");
    expect(
      host.received.filter(
        (message) => message.feature === "desktopUpdates" && message.name === "download",
      ),
    ).toEqual([]);
    const download = host.waitForHost("request", "desktopUpdates", "download");
    await desktop.panel.getByRole("button", { name: "Download", exact: true }).click();
    expect((await download).payload).toEqual({ channel: "Stable", build: 106 });
    await desktop.panel.getByRole("button", { name: "Install and Restart" }).click();
    const review = page.getByRole("dialog", { name: "Install and Restart" });
    await expect(review.getByRole("button", { name: "Cancel" })).toBeFocused();
    await expect(review).toContainText("Desktop build 106");
    await page.keyboard.press("Escape");
    await expect(review).toBeHidden();
    await expect(desktop.trigger).toBeFocused();
    expect(host.received.some((message) => message.name === "requestRestart")).toBe(false);

    await desktop.open();
    await desktop.panel.getByRole("button", { name: "Install and Restart" }).click();
    const request = host.waitForHost("request", "desktopUpdates", "requestRestart");
    await review.getByRole("button", { name: "Install and Restart" }).click();
    expect((await request).payload).toEqual(readyDesktopUpdate.readyToInstall);
    await expect(review).toBeHidden();
    expect(
      host.received.some((message) => message.feature === "settings" && message.name === "set"),
    ).toBe(false);
  },
);

fixture(
  "Ask distinguishes scheduling once from Always and retains restart in Always",
  async ({ page, desktop }) => {
    const host = desktop.host;
    host.onHost("request", "desktopUpdates", "nextQuit", (request) => {
      expect(request.payload).toEqual({ channel: "Stable" });
      host.respond(request, desktop.change({ installOnQuit: "Once" }));
    });
    host.onHost("request", "settings", "set", (request) => {
      expect(request.payload).toEqual({ key: "updates.mode", value: "Always" });
      desktop.change({ mode: "Always", installOnQuit: "Always" });
      host.respond(request, {});
    });
    await desktop.start(readyDesktopUpdate);
    for (const [action, summary] of [
      ["Install on Next Quit", "Scheduled for next quit"],
      ["Always install on quit", "Installs automatically on quit"],
    ]) {
      await desktop.open();
      await desktop.panel.getByRole("button", { name: action, exact: true }).click();
      const review = page.getByRole("dialog", { name: action, exact: true });
      await review.getByRole("button", { name: action, exact: true }).click();
      await expect(review).toBeHidden();
      await desktop.open();
      await expect(desktop.panel.getByRole("status")).toContainText(summary);
      await desktop.panel.getByRole("button", { name: "Close desktop updates" }).click();
    }
    await desktop.open();
    await expect(desktop.panel.getByRole("button", { name: "Always install on quit" })).toHaveCount(
      0,
    );
    await expect(desktop.panel.getByRole("button", { name: "Restart to Update" })).toBeVisible();
  },
);

fixture(
  "shows a server hold, separate check and download recovery, and a stale review",
  async ({ page, desktop }) => {
    const host = desktop.host;
    await desktop.start({
      ...readyDesktopUpdate,
      phase: "Waiting",
      mode: "Off",
      readyToInstall: null,
      eligibleBuild: null,
      workerCeiling: 104,
      detail: "Waiting for an update at or below server build 104.",
    });
    await desktop.open();
    await expect(desktop.panel).toContainText("server build 104");
    await expect(desktop.panel).toContainText("updates.ignoreServerVersions");

    desktop.change({
      phase: "Failed",
      detail: "Could not check for desktop updates. The release feed is unavailable.",
      manualReleaseUrl: releasePage,
    });
    await expect(desktop.panel.getByRole("button", { name: "Retry Check" })).toBeVisible();
    const manualDownload = desktop.panel.getByRole("link", { name: "Manual Download" });
    await expect(manualDownload).toHaveAttribute("href", releasePage);
    host.onHost("request", "desktopUpdates", "openRelease", (request) => host.respond(request, {}));
    const openRelease = host.waitForHost("request", "desktopUpdates", "openRelease");
    await manualDownload.click();
    expect((await openRelease).payload).toEqual({});

    desktop.change({
      phase: "Available",
      detail: null,
      eligibleBuild: 108,
      workerCeiling: 108,
      downloadingBuild: 108,
      readyToInstall: readyDesktopUpdate.readyToInstall,
      manualReleaseUrl: null,
    });
    await expect(desktop.panel).toContainText("Downloading build 108");
    await expect(desktop.panel).toContainText("Build 104 → 106");
    desktop.change({
      downloadingBuild: null,
      downloadError: "Could not download build 108.",
      manualReleaseUrl: releasePage,
    });
    await expect(desktop.panel.getByRole("button", { name: "Retry Download" })).toBeVisible();

    await desktop.panel.getByRole("button", { name: "Install and Restart" }).click();
    const review = page.getByRole("dialog", { name: "Install and Restart" });
    desktop.change({
      readyToInstall: { id: "54f8156a-4c2f-4c75-861a-2f42478bc5f6", channel: "Stable", build: 108 },
      downloadError: null,
    });
    await expect(review).toContainText("Desktop build 106");
    await expect(review).toContainText("The ready update changed");
    await expect(review.getByRole("button", { name: "Install and Restart" })).toBeDisabled();
    await review.getByRole("button", { name: "Cancel" }).click();
    expect(host.received.some((message) => message.name === "requestRestart")).toBe(false);
  },
);

fixture(
  "keeps a compact desktop control and a named runner control with both updates ready",
  async ({ page, desktop }) => {
    const atlas = await MockHost.start({
      distDir,
      buildNumber: "1.2.3.105",
      sessions: [mockSession("atlas", "atlas", "acp")],
    });
    try {
      await page.setViewportSize({ width: 390, height: 700 });
      await desktop.start(readyDesktopUpdate);
      desktop.host.publishHost("remoteAgents", "changed", {
        agents: [{ name: "Atlas", url: atlas.url, token: "fixture" }],
      });
      await atlas.waitUntilEstablished();
      await page.locator(".session-chip.remote").click();
      atlas.publishHost("updates", "pending", { holds: [], manual: true });
      const runner = page.getByRole("button", { name: "Atlas update ready", exact: true });
      await expect(runner).toBeVisible();
      await expect(desktop.trigger.locator(".desktop-update-trigger-label")).toBeHidden();
      await expect(desktop.trigger).toHaveAccessibleName("Desktop update ready");
      await desktop.open();
      const nativeClose = await page
        .getByRole("button", { name: "Close", exact: true })
        .boundingBox();
      await expect(page.getByRole("menuitem", { name: "Menu", exact: true })).toBeVisible();
      if (nativeClose === null) throw new Error("The native Close control is missing.");
      expect(nativeClose.x + nativeClose.width).toBeLessThanOrEqual(390);
      await expect(runner).toBeVisible();
      const box = await desktop.panel.boundingBox();
      const restart = await desktop.panel
        .getByRole("button", { name: "Restart to Update" })
        .boundingBox();
      const next = await desktop.panel
        .getByRole("button", { name: "Install on Next Quit" })
        .boundingBox();
      if (box === null || next === null || restart === null)
        throw new Error("The update actions are not visible.");
      expect(box.x + box.width).toBeLessThanOrEqual(390);
      expect(next.y).toBeGreaterThan(restart.y);
    } finally {
      await atlas.close();
    }
  },
);

fixture(
  "Welcome with a native title bar offers desktop actions without a workspace",
  async ({ desktop }) => {
    await desktop.start(readyDesktopUpdate, true);
    await expect(
      desktop.page.locator(".welcome-desktop-update .desktop-update-trigger"),
    ).toBeVisible();
    await desktop.open();
    await expect(desktop.panel).toContainText("Build 104 → 106");
    await desktop.panel.getByRole("button", { name: "Restart to Update" }).press("Escape");
    await expect(desktop.trigger).toBeFocused();
  },
);
