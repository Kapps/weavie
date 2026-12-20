import { fileURLToPath } from "node:url";
import { expect, type Page } from "@playwright/test";
import type { DesktopUpdateStatus } from "../../src/chrome/desktop-update-store";
import { CommandIds } from "../../src/commands/types";
import { MockHost, mockCommand, mockSession } from "../mock-host";
import { test } from "./network-fixtures";

export const DESKTOP_BUILD = "1.2.3.104";

export const readyDesktopUpdate: DesktopUpdateStatus = {
  installedBuild: 104,
  installedVersion: "1.2.3",
  mode: "Ask",
  channel: "Stable",
  phase: "Available",
  eligibleBuild: 106,
  newestBuild: 106,
  workerCeiling: null,
  isChecking: false,
  detail: null,
  downloadingBuild: null,
  readyToInstall: { id: "a183f50a-1d28-4f03-9758-86d60d705d3b", channel: "Stable", build: 106 },
  downloadError: null,
  installRecovery: null,
  manualReleaseUrl: null,
  installOnQuit: "None",
  ignoreServerVersions: false,
};

function desktopCommand(id: string, title: string) {
  return {
    ...mockCommand({
      id,
      title,
      runsIn: "web",
      owner: "client",
      scope: "host",
      executionLane: id,
      keys: [],
    }),
    showInPalette: true,
  };
}

export const desktopUpdateCommands = {
  check: desktopCommand(CommandIds.checkDesktopUpdate, "Check for Desktop Updates"),
  download: desktopCommand(CommandIds.downloadDesktopUpdate, "Download Desktop Update"),
  openRelease: desktopCommand(CommandIds.openDesktopReleasePage, "Open Weavie Releases"),
  restart: desktopCommand(CommandIds.restartDesktopForUpdate, "Restart Desktop to Update"),
  nextQuit: desktopCommand(
    CommandIds.desktopUpdateOnNextQuit,
    "Install Desktop Update on Next Quit",
  ),
  always: desktopCommand(
    CommandIds.alwaysInstallDesktopUpdates,
    "Always Install Desktop Updates on Quit",
  ),
};

export const desktopDistDir = fileURLToPath(new URL("../../dist", import.meta.url));

export const desktopTest = test.extend<{ desktop: DesktopFixture }>({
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
    host.onHost("request", "desktopUpdates", "usableStartup", (request) =>
      host.respond(request, {}),
    );
  }

  static async create(page: Page): Promise<DesktopFixture> {
    const check = { ...desktopUpdateCommands.check, keys: ["ctrl+alt+u"] };
    const host = await MockHost.start({
      distDir: desktopDistDir,
      buildNumber: DESKTOP_BUILD,
      desktopUpdates: true,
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
      ({ status, welcome, version, bridgeUrl }) => {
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
          const socket = new WebSocket(bridgeUrl);
          socket.addEventListener("message", (message) => window.__weavieReceive?.(message.data));
          window.__weaviePostMessage = (message) => {
            if (socket.readyState === WebSocket.OPEN) socket.send(message);
            else socket.addEventListener("open", () => socket.send(message), { once: true });
          };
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
      { status, welcome, version: DESKTOP_BUILD, bridgeUrl: this.host.bridgeUrl },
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
