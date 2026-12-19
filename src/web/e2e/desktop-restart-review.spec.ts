import { expect } from "@playwright/test";
import type { DesktopRestartReview } from "../src/chrome/desktop-update-store";
import { desktopDistDir, readyDesktopUpdate, desktopTest as test } from "./harness/desktop-updates";
import { MockHost, mockSession } from "./mock-host";

const openTerminal = { workspace: "Editor", session: "Shipping", reason: "Terminal 1 is open" };
const initial: DesktopRestartReview = {
  id: "c67c367c-61df-4c7c-8b6a-493014854698",
  risks: [openTerminal, { workspace: "Tools", session: "Build", reason: "Agent is working" }],
};
const updated: DesktopRestartReview = {
  id: "06082567-4134-4765-ad03-440a4cf25c28",
  risks: [
    openTerminal,
    { workspace: "Tools", session: "Build", reason: "Agent is waiting for your input" },
  ],
};

test("shows changed local work and leaves the selected remote agent running on cancellation", async ({
  desktop,
  page,
}) => {
  const session = mockSession("atlas-slot", "Remote build", "acp");
  const atlas = await MockHost.start({ distDir: desktopDistDir, sessions: [session] });
  const home = desktop.host;
  try {
    await desktop.start(readyDesktopUpdate);
    home.publishHost("remoteAgents", "changed", {
      agents: [{ name: "Atlas", url: atlas.url, token: "fixture" }],
    });
    await atlas.waitUntilEstablished();
    await page.locator(".session-chip.remote").click();

    home.onHost("request", "desktopUpdates", "reviewRestart", (request) => {
      expect(request.payload).toEqual(readyDesktopUpdate.readyToInstall);
      home.respond(request, initial);
    });
    home.onHost("request", "desktopUpdates", "requestRestart", (request) => {
      expect(request.payload).toEqual({ reviewId: initial.id });
      home.respond(request, { review: updated });
    });
    await desktop.open();
    await desktop.panel.getByRole("button", { name: "Restart to Update" }).click();
    const dialog = page.getByRole("dialog", { name: "Restart to Update", exact: true });
    const risks = dialog.getByRole("list", { name: "Local work affected by restart" });
    const second = risks.getByRole("listitem").filter({ hasText: "Tools · Build" });
    await expect(second).toContainText("Agent is working");
    await expect(risks).toContainText("Terminal 1 is open");
    await expect(dialog).toContainText("drafts for remote sessions");
    await expect(dialog).toContainText("Only the last workspace may reopen");
    await expect(dialog).toContainText("Remote agents and terminals keep running.");

    const row = await second.boundingBox();
    const reason = await second.getByText("Agent is working").boundingBox();
    if (row === null || reason === null)
      throw new Error("The second window's risk row is missing.");
    expect(reason.y + reason.height).toBeLessThanOrEqual(row.y + row.height);
    await expect(dialog.getByRole("button", { name: "Cancel" })).toBeFocused();
    await page.keyboard.press("Shift+Tab");
    await expect(risks).toBeFocused();

    await dialog.getByRole("button", { name: "Restart to Update" }).click();
    await expect(
      dialog.getByText("Work changed. Review the list before restarting."),
    ).toBeVisible();
    await expect(second).toContainText("Agent is waiting for your input");
    await expect(dialog.getByRole("button", { name: "Cancel" })).toBeFocused();
    await page.keyboard.press("Escape");
    await expect(dialog).toBeHidden();
    await expect(desktop.trigger).toBeFocused();
    await expect(desktop.trigger).toHaveAccessibleName("Desktop update ready");
    await expect(page.locator(".session-chip.active")).toHaveAttribute(
      "data-session-slot",
      session.id,
    );

    atlas.publishAgentPane(session.address, {
      providerId: "acp",
      type: "item-completed",
      itemId: "progress-after-cancel",
      itemType: "agentMessage",
      status: "completed",
      text: "The remote build is still running.",
    });
    await expect(
      page.getByText("The remote build is still running.", { exact: true }),
    ).toBeVisible();
    expect(home.received.filter((message) => message.name === "requestRestart")).toHaveLength(1);
    expect(
      atlas.received.filter(
        (message) => message.feature === "desktopUpdates" || message.feature === "updates",
      ),
    ).toEqual([]);
  } finally {
    await atlas.close();
  }
});

test("blocks restart while windows are missing and cancels an outstanding review", async ({
  desktop,
  page,
}) => {
  const host = desktop.host;
  await desktop.start(readyDesktopUpdate);
  await desktop.open();
  const review = host.waitForHost("request", "desktopUpdates", "reviewRestart");
  await desktop.panel.getByRole("button", { name: "Restart to Update" }).click();
  const dialog = page.getByRole("dialog", { name: "Restart to Update", exact: true });
  await expect(dialog.getByText("Checking work in every Weavie window…")).toBeVisible();
  await expect(dialog.getByRole("button", { name: "Restart to Update" })).toBeDisabled();
  await expect(dialog.getByRole("list")).toHaveCount(0);
  host.respond(await review, null, "The Tools window did not respond. Check it before restarting.");
  await expect(
    dialog.getByText("The Tools window did not respond.", { exact: false }),
  ).toBeVisible();
  const check = host.waitForHost("request", "desktopUpdates", "reviewRestart", host.checkpoint());
  await dialog.getByRole("button", { name: "Retry Review" }).click();
  const retry = await check;
  const cancel = host.waitForHost("cancel", "desktopUpdates", "reviewRestart");
  await page.keyboard.press("Escape");
  expect((await cancel).requestId).toBe(retry.requestId);
  await expect(dialog).toBeHidden();
  await expect(desktop.trigger).toBeFocused();
  expect(host.received.some((message) => message.name === "requestRestart")).toBe(false);
});

test("opens a fresh review when work changes before the native close", async ({
  desktop,
  page,
}) => {
  const host = desktop.host;
  let reviews = 0;
  host.onHost("request", "desktopUpdates", "reviewRestart", (request) =>
    host.respond(request, ++reviews === 1 ? initial : updated),
  );
  host.onHost("request", "desktopUpdates", "requestRestart", (request) =>
    host.respond(request, { review: null }),
  );
  await desktop.start(readyDesktopUpdate);
  await desktop.open();
  await desktop.panel.getByRole("button", { name: "Restart to Update" }).click();
  const dialog = page.getByRole("dialog", { name: "Restart to Update", exact: true });
  await expect(dialog.getByText("Agent is working")).toBeVisible();
  await dialog.getByRole("button", { name: "Restart to Update" }).click();
  await expect(dialog).toBeHidden();

  host.publishHost("desktopUpdates", "restartRejected", {
    message: "Work changed. Review the current work before restarting.",
    reviewAgain: true,
  });
  await expect(dialog.getByText("Agent is waiting for your input")).toBeVisible();
  await expect(dialog.getByRole("button", { name: "Cancel" })).toBeFocused();
  expect(host.received.filter((message) => message.name === "requestRestart")).toHaveLength(1);
});
