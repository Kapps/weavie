import { fileURLToPath } from "node:url";
import { expect, type Page } from "@playwright/test";
import type { DesktopUpdateStatus } from "../src/chrome/desktop-update-store";
import { CommandIds } from "../src/commands/types";
import { test } from "./harness/network-fixtures";
import { MockHost, mockCommand, mockSession } from "./mock-host";

const distDir = fileURLToPath(new URL("../dist", import.meta.url));
const desktopCheck = {
  ...mockCommand({
    id: CommandIds.checkDesktopUpdate,
    title: "Check for Desktop Updates",
    runsIn: "web",
    owner: "client",
    scope: "host",
    executionLane: CommandIds.checkDesktopUpdate,
    keys: [],
  }),
  showInPalette: true,
};
const runnerRestart = {
  ...mockCommand({
    id: CommandIds.restartForUpdate,
    title: "Restart Now for Update",
    runsIn: "core",
    owner: "backend",
    scope: "session",
    executionLane: CommandIds.restartForUpdate,
    keys: [],
  }),
  showInPalette: true,
};
const desktopDownload = {
  ...desktopCheck,
  id: CommandIds.downloadDesktopUpdate,
  title: "Download Desktop Update",
};
const ready: DesktopUpdateStatus = {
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
  manualReleaseUrl: null,
  installOnQuit: "None",
  ignoreServerVersions: false,
};

function paletteRow(page: Page, title: string) {
  return page.locator(".tb-omnibar-row").filter({ hasText: title });
}

async function searchPalette(page: Page, query: string): Promise<void> {
  const palette = page.locator(".tb-omnibar-input");
  await palette.click();
  await palette.fill(`>${query}`);
}

test("desktop and runner update commands keep their owners with a remote tab selected", async ({
  page,
}) => {
  const session = mockSession("atlas-slot", "atlas", "acp");
  const home = await MockHost.start({
    distDir,
    buildNumber: "1.2.3.104",
    sessions: [mockSession("local-slot", "local", "acp")],
    commandCatalog: { commands: [desktopCheck, desktopDownload], keybindings: [] },
  });
  const atlas = await MockHost.start({
    distDir,
    sessions: [session],
    commandCatalog: { commands: [desktopCheck, runnerRestart], keybindings: [] },
  });
  try {
    await page.addInitScript((snapshot) => {
      window.__WEAVIE_DESKTOP_UPDATES__ = snapshot;
      window.__WEAVIE_SHELL__ = {
        platform: "linux",
        chrome: {
          menus: true,
          caption: "press",
          resizeHandles: false,
          barHeight: null,
          controls: { start: [], end: ["minimize", "maximize-toggle", "close"] },
          inset: { start: 0, end: 0 },
        },
        workspaceLabel: "test",
        recents: [],
        buildNumber: "1.2.3.104",
      };
    }, ready);
    for (const verb of ["status", "check", "download"]) {
      home.onHost("request", "desktopUpdates", verb, (message) => home.respond(message, ready));
    }
    atlas.onSession(session.address, "request", "commands", "invoke", (message) =>
      atlas.respond(message, { ok: true }),
    );
    await page.goto(home.pageUrl(), { waitUntil: "domcontentloaded" });
    await home.waitUntilEstablished();
    home.publishHost("remoteAgents", "changed", {
      agents: [{ name: "Atlas", url: atlas.url, token: "runner-token" }],
    });
    await atlas.waitUntilEstablished();
    await page.locator(".session-chip.remote").click();
    await expect(page.locator(".session-chip.active")).toHaveAttribute(
      "data-session-slot",
      session.id,
    );

    const paletteCheck = home.waitForHost("request", "desktopUpdates", "check", home.checkpoint());
    await searchPalette(page, "Check for Desktop Updates");
    await paletteRow(page, desktopCheck.title).click();
    expect((await paletteCheck).payload).toEqual({});

    const agentCheck = home.waitForHost("request", "desktopUpdates", "check", home.checkpoint());
    const agentResponse = await atlas.requestHost("device", "command", {
      id: desktopCheck.id,
      args: { channel: "Latest", build: 999, backendId: "remote:Atlas" },
      session: session.address,
    });
    expect((await agentCheck).payload).toEqual({});
    expect(agentResponse.payload).toMatchObject({
      ok: true,
      message: "Desktop build 106 is ready to install.",
    });
    const download = home.waitForHost("request", "desktopUpdates", "download", home.checkpoint());
    const downloadResult = await atlas.requestHost("device", "command", {
      id: desktopDownload.id,
      args: { channel: "Latest", build: 999 },
      session: session.address,
    });
    expect((await download).payload).toEqual({ channel: "Stable", build: 106 });
    expect(downloadResult.payload).toMatchObject({ ok: true });

    const unbound = await atlas.requestSession(session.address, "commands", "run", {
      id: desktopCheck.id,
      args: {},
    });
    expect(unbound.payload).toMatchObject({ ok: false });

    const restart = atlas.waitForSession(
      session.address,
      "request",
      "commands",
      "invoke",
      atlas.checkpoint(),
    );
    await searchPalette(page, runnerRestart.title);
    await paletteRow(page, runnerRestart.title).click();
    expect((await restart).payload).toMatchObject({ id: runnerRestart.id });
    expect(atlas.received.filter((message) => message.feature === "desktopUpdates")).toEqual([]);
    expect(
      home.received.filter(
        (message) => message.feature === "commands" && message.name === "invoke",
      ),
    ).toEqual([]);
  } finally {
    await atlas.close();
    await home.close();
  }
});
