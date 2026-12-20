import { fileURLToPath } from "node:url";
import { expect, type Page } from "@playwright/test";
import { CommandIds } from "../src/commands/types";
import {
  DESKTOP_BUILD,
  desktopTest as desktopFixture,
  desktopUpdateCommands,
  readyDesktopUpdate,
} from "./harness/desktop-updates";
import { test } from "./harness/network-fixtures";
import { MockHost, mockCommand, mockSession } from "./mock-host";

const distDir = fileURLToPath(new URL("../dist", import.meta.url));
const { check: desktopCheck, download: desktopDownload } = desktopUpdateCommands;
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
    buildNumber: DESKTOP_BUILD,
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
    }, readyDesktopUpdate);
    for (const verb of ["status", "check", "download"]) {
      home.onHost("request", "desktopUpdates", verb, (message) =>
        home.respond(message, readyDesktopUpdate),
      );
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

desktopFixture(
  "a reconnected worker releases the Stable hold and cancelling restart leaves both offers ready",
  async ({ page, desktop }) => {
    const atlas = await MockHost.start({
      distDir,
      buildNumber: "1.2.3.104",
      sessions: [mockSession("atlas", "atlas", "acp")],
    });
    const home = desktop.host;
    const observations: unknown[] = [];
    home.onHost("event", "desktopUpdates", "observeWorker", (message) => {
      observations.push(message.payload);
    });
    try {
      await desktop.start({
        ...readyDesktopUpdate,
        phase: "Waiting",
        workerCeiling: 104,
        eligibleBuild: null,
        readyToInstall: null,
        detail: "Waiting for an update at or below server build 104.",
      });
      home.publishHost("remoteAgents", "changed", {
        agents: [{ name: "Atlas", url: atlas.url, token: "fixture" }],
      });
      await expect
        .poll(() => observations)
        .toContainEqual(
          expect.objectContaining({
            state: "catalog",
            catalog: expect.objectContaining({ buildNumber: "1.2.3.104", hasLoadedSessions: true }),
          }),
        );
      await page.locator(".session-chip.remote").click();
      await desktop.open();
      await expect(desktop.panel.getByRole("status")).toContainText("server build 104");
      await expect(desktop.panel.getByRole("button", { name: "Restart to Update" })).toHaveCount(0);

      atlas.restartWorker("1.2.3.106");
      await expect
        .poll(() => observations)
        .toContainEqual(
          expect.objectContaining({
            state: "catalog",
            catalog: expect.objectContaining({ buildNumber: "1.2.3.106", hasLoadedSessions: true }),
          }),
        );
      expect(observations).toContainEqual(expect.objectContaining({ state: "dropped" }));
      desktop.change({
        phase: "Available",
        workerCeiling: 106,
        eligibleBuild: 106,
        downloadingBuild: 106,
        detail: null,
      });
      await expect(desktop.panel.getByRole("status")).toContainText("Downloading");
      desktop.change({ downloadingBuild: null, readyToInstall: readyDesktopUpdate.readyToInstall });
      atlas.publishHost("updates", "pending", { holds: [], manual: true });
      const runner = page.getByRole("button", { name: "Atlas update ready", exact: true });
      await expect(runner).toBeVisible();
      await expect(desktop.panel.getByRole("status")).toContainText("Build 104 → 106");

      home.onHost("request", "desktopUpdates", "reviewRestart", (request) =>
        home.respond(request, {
          id: "a1ef8a77-de60-4221-ba42-72edbe7244b7",
          risks: [{ workspace: "Local", session: "shell", reason: "Open terminal" }],
        }),
      );
      await desktop.panel.getByRole("button", { name: "Restart to Update" }).click();
      const review = page.getByRole("dialog", { name: "Restart to Update" });
      await expect(review.getByText("Open terminal")).toBeVisible();
      await review.getByRole("button", { name: "Cancel" }).click();
      await expect(review).toBeHidden();
      await expect(desktop.trigger).toHaveAccessibleName("Desktop update ready");
      await expect(runner).toBeVisible();
      expect(
        home.received.filter(
          ({ feature, name }) =>
            feature === "desktopUpdates" &&
            ["check", "download", "requestRestart", "nextQuit"].includes(name),
        ),
      ).toEqual([]);
      expect(atlas.received.filter(({ feature }) => feature === "desktopUpdates")).toEqual([]);
    } finally {
      await atlas.close();
    }
  },
);
