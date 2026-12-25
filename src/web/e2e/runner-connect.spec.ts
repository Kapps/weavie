import { dirname } from "node:path";
import { expect } from "@playwright/test";
import { runCommand } from "./harness/actions";
import { test } from "./harness/network-fixtures";
import { launchRunner, runnerBuilt } from "./harness/weavie-runner";

test.describe("runner browser entry", () => {
  test.skip(!runnerBuilt(), "Weavie.Runner not built (run `dotnet build src/Weavie.Runner`)");

  test("signs in once, opens a folder from the home screen, and reopens it from the same address", async ({
    page,
  }) => {
    const runner = await launchRunner({
      fakeScript: null,
      inference: "disabled",
      automaticInference: false,
      setupCompleted: true,
      markdownView: "source",
      progressDisplay: "all",
      foldWorkflowStages: true,
      reviewScreensAhead: 2,
      workspaceSeed: null,
    });
    try {
      await page.goto(`${runner.url}/?token=${runner.token}`, { waitUntil: "domcontentloaded" });
      expect(new URL(page.url()).search).toBe("");

      await page.getByRole("textbox", { name: "Runner token" }).fill("wrong-token");
      await page.getByRole("button", { name: "Connect" }).click();
      await expect(page.getByRole("alert")).toHaveText("That token was not accepted.");

      await page.getByRole("textbox", { name: "Runner token" }).fill(runner.token);
      await page.getByRole("button", { name: "Connect" }).click();

      await page.getByRole("button", { name: "Open Folder…" }).click();
      const dialog = page.getByRole("dialog", { name: "Open Folder" });
      await dialog.getByRole("textbox").fill(runner.workspace);
      await dialog.getByRole("button", { name: "Open", exact: true }).click();

      await expect(page.locator(".layout-root")).toBeVisible({ timeout: 30_000 });
      const workspaceUrl = page.url();
      expect(new URL(workspaceUrl).search).toBe("");
      expect(new URL(workspaceUrl).hash).toBe("");

      await expect(page.locator("#splash")).toHaveCount(0, { timeout: 30_000 });
      await runCommand(page, "Open Folder…");
      await expect(dialog.getByRole("textbox")).toHaveValue(dirname(runner.workspace));
      await page.keyboard.press("Escape");

      await page.goto(runner.url, { waitUntil: "domcontentloaded" });
      await expect(page.locator(".layout-root")).toBeVisible({ timeout: 30_000 });
      expect(page.url()).toBe(workspaceUrl);
      await expect(page.getByRole("textbox", { name: "Runner token" })).toHaveCount(0);
    } finally {
      // With the page still open: stopping the runner must not wait for its connection to end.
      await runner.stop();
    }
  });
});
