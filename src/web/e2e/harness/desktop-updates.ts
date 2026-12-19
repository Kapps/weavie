import type { DesktopUpdateStatus } from "../../src/chrome/desktop-update-store";
import { CommandIds } from "../../src/commands/types";
import { mockCommand } from "../mock-host";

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
