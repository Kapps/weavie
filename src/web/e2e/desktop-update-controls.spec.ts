import { expect } from "@playwright/test";
import {
  desktopDistDir,
  desktopUpdateCommands,
  desktopTest as fixture,
  readyDesktopUpdate,
} from "./harness/desktop-updates";
import { MockHost, mockSession } from "./mock-host";

const releasePage = "https://github.com/Kapps/weavie/releases";

for (const welcome of [true, false]) {
  fixture(
    `reports the installed build on a usable ${welcome ? "Welcome" : "workspace"} page`,
    async ({ page, desktop }) => {
      const startup = desktop.host.waitForHost("request", "desktopUpdates", "usableStartup");
      await desktop.start(readyDesktopUpdate, welcome);
      await startup;
      if (welcome) {
        await expect(page.getByRole("button", { name: /Open Folder/ })).toBeVisible();
      } else {
        await expect(page.locator('.editor[data-ready="true"]')).toBeAttached();
      }
      const reply = await desktop.host.requestHost("desktopUpdates", "installOutcome", {
        id: "5357982d-0ed0-4721-9c75-1da566099e93",
        installedBuild: 106,
        error: null,
      });
      expect(reply.payload).toEqual({ shown: true });
      await expect(page.getByText("Weavie desktop updated to build 106")).toHaveCount(1);
    },
  );
}

fixture(
  "keeps startup unacknowledged when the workspace editor fails",
  async ({ page, desktop }) => {
    await page.route("**/assets/editor-host-*.js", (route) => route.abort());
    await desktop.start(readyDesktopUpdate);
    await expect(page.getByText("The editor failed to load. Reload to try again.")).toBeVisible();
    await expect(page.locator("#splash")).toHaveCount(0);
    expect(desktop.host.received.some((message) => message.name === "usableStartup")).toBe(false);
  },
);

fixture("offers the official download after a failed install", async ({ page, desktop }) => {
  await desktop.start(readyDesktopUpdate, true);
  const failure = "Weavie restored the previous build after installation failed.";
  const reply = await desktop.host.requestHost("desktopUpdates", "installOutcome", {
    id: "5357982d-0ed0-4721-9c75-1da566099e93",
    installedBuild: null,
    error: failure,
  });
  expect(reply.payload).toEqual({ shown: true });
  await expect(page.getByText(failure)).toBeVisible();
  desktop.host.onHost("request", "desktopUpdates", "openRelease", (request) =>
    desktop.host.respond(request, {}),
  );
  const manual = desktop.host.waitForHost("request", "desktopUpdates", "openRelease");
  await page.getByRole("button", { name: "Manual Download" }).click();
  await manual;
});

fixture(
  "one notice names the installed build and the failed automatic restart",
  async ({ page, desktop }) => {
    await desktop.start(readyDesktopUpdate, true);
    const detail = "Weavie could not reopen automatically.";
    const reply = await desktop.host.requestHost("desktopUpdates", "installOutcome", {
      id: "5357982d-0ed0-4721-9c75-1da566099e93",
      installedBuild: 106,
      error: detail,
    });
    expect(reply.payload).toEqual({ shown: true });
    await expect(page.getByText(`Weavie desktop updated to build 106. ${detail}`)).toHaveCount(1);
    await expect(page.getByRole("button", { name: "Manual Download" })).toHaveCount(0);
  },
);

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
    const reviewId = "9410ba9c-ecaf-41b8-8b61-a9a4eea9de22";
    host.onHost("request", "desktopUpdates", "reviewRestart", (request) => {
      expect(request.payload).toEqual(readyDesktopUpdate.readyToInstall);
      host.respond(request, { id: reviewId, risks: [] });
    });
    host.onHost("request", "desktopUpdates", "requestRestart", (request) =>
      host.respond(request, { review: null }),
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
    expect((await request).payload).toEqual({ reviewId });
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
      newestBuild: 110,
      workerCeiling: 108,
      downloadingBuild: 108,
      readyToInstall: readyDesktopUpdate.readyToInstall,
      manualReleaseUrl: null,
    });
    await expect(desktop.panel).toContainText("Downloading build 108");
    await expect(desktop.panel).toContainText("Build 104 → 106");
    await expect(desktop.panel).toContainText("Stable updates are limited to server build 108");
    desktop.change({
      downloadingBuild: null,
      downloadError: "Could not download build 108.",
      manualReleaseUrl: releasePage,
    });
    host.onHost("request", "desktopUpdates", "download", (request) =>
      host.respond(request, desktop.change({ downloadingBuild: 108, downloadError: null })),
    );
    const retry = host.waitForHost("request", "desktopUpdates", "download");
    await desktop.panel
      .getByRole("button", { name: "Retry Download build 108", exact: true })
      .click();
    expect((await retry).payload).toEqual({ channel: "Stable", build: 108 });

    const reviewRequest = host.waitForHost("request", "desktopUpdates", "reviewRestart");
    await desktop.panel.getByRole("button", { name: "Install and Restart" }).click();
    const review = page.getByRole("dialog", { name: "Install and Restart" });
    await reviewRequest;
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

for (const [mode, installOnQuit, schedule] of [
  ["Ask", "Once", "Scheduled for next quit"],
  ["Always", "Always", "Installs automatically on quit"],
] as const) {
  fixture(
    `keeps the ${installOnQuit} schedule visible alongside a failed check`,
    async ({ desktop }) => {
      await desktop.start({ ...readyDesktopUpdate, mode, installOnQuit });
      await desktop.open();
      const status = desktop.panel.getByRole("status");
      await expect(status).toContainText(schedule);

      const error = "Could not check for desktop updates. The release feed timed out.";
      desktop.change({ phase: "Failed", detail: error, manualReleaseUrl: releasePage });
      await expect(status).toContainText(error);
      await expect(status).toContainText(schedule);
      await expect(desktop.panel.getByRole("button", { name: "Retry Check" })).toBeVisible();

      desktop.change({ readyToInstall: null, installOnQuit: "None" });
      await expect(status).toContainText(error);
      await expect(status).not.toContainText(schedule);
    },
  );
}

fixture(
  "reopens desktop updates with manual recovery after a protected installation refuses restart",
  async ({ page, desktop }) => {
    const host = desktop.host;
    const reviewId = "19d550db-ff25-48f1-9a4e-3c477d56a897";
    const destination = "/opt/Weavie 104";
    let restarts = 0;
    host.onHost("request", "desktopUpdates", "reviewRestart", (request) =>
      host.respond(request, { id: reviewId, risks: [] }),
    );
    host.onHost("request", "desktopUpdates", "requestRestart", (request) => {
      restarts++;
      host.respond(request, { review: null });
      desktop.change({
        installRecovery: {
          destination,
          instructions: "Move the entire Weavie folder to a writable location.",
        },
        manualReleaseUrl: releasePage,
      });
      host.publishHost("desktopUpdates", "restartRejected", {
        message: "Update blocked by installation permissions",
        reviewAgain: false,
        showRecovery: true,
      });
    });
    host.onHost("request", "desktopUpdates", "openRelease", (request) => host.respond(request, {}));

    await desktop.start(readyDesktopUpdate);
    await desktop.open();
    await desktop.panel.getByRole("button", { name: "Restart to Update" }).click();
    const review = page.getByRole("dialog", { name: "Restart to Update" });
    await review.getByRole("button", { name: "Restart to Update" }).click();
    await expect(desktop.panel.getByText(destination, { exact: true })).toBeVisible();
    await expect(desktop.panel.getByRole("status")).toContainText(
      "Update blocked by installation permissions",
    );
    await expect(desktop.panel.getByRole("button", { name: "Install on Next Quit" })).toBeHidden();
    await expect(
      desktop.panel.getByRole("button", { name: "Always install on quit" }),
    ).toBeHidden();
    const download = desktop.panel.getByRole("link", { name: "Manual Download" });
    await expect(download).toHaveAttribute("href", releasePage);
    const open = host.waitForHost("request", "desktopUpdates", "openRelease");
    await download.click();
    expect((await open).payload).toEqual({});
    await desktop.panel.getByRole("button", { name: "Retry Install" }).click();
    await review.getByRole("button", { name: "Cancel" }).click();
    expect(restarts).toBe(1);
  },
);

fixture(
  "keeps a compact desktop control and a named runner control with both updates ready",
  async ({ page, desktop }) => {
    const atlas = await MockHost.start({
      distDir: desktopDistDir,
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
    const startup = desktop.host.waitForHost("request", "desktopUpdates", "usableStartup");
    await desktop.start(readyDesktopUpdate, true);
    await expect(
      desktop.page.locator(".welcome-desktop-update .desktop-update-trigger"),
    ).toBeVisible();
    await startup;
    expect((await desktop.host.requestHost("desktopUpdates", "reviewWindow", {})).payload).toEqual(
      {},
    );
    await desktop.open();
    await expect(desktop.panel).toContainText("Build 104 → 106");
    await desktop.panel.getByRole("button", { name: "Restart to Update" }).press("Escape");
    await expect(desktop.trigger).toBeFocused();
    desktop.host.publishHost("desktopUpdates", "restartRejected", {
      message: "The installation location is read-only.",
      reviewAgain: false,
    });
    await expect(desktop.page.getByText("The installation location is read-only.")).toBeVisible();
    await expect(desktop.trigger).toHaveAccessibleName("Desktop update ready");
  },
);
