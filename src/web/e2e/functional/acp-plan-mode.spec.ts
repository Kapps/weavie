import { openRoleMenu, setFakeAcpMode } from "../harness/acp-session";
import { createSession } from "../harness/actions";
import { expect, test } from "../harness/fixtures";

test("Plan shortcut changes ACP collaboration without changing permissions", async ({
  page,
  weavie,
}) => {
  await setFakeAcpMode(page, weavie.home, "collaboration-mode");
  await createSession(page, { branch: "acp-plan-mode", provider: "fake-acp" });

  const surface = page.locator('[data-surface="structured-agent"]');
  // Neither shows beside the model while it is what the session started on; the menu names both, and only the
  // collaboration control advertises the Plan shortcut.
  const menu = await openRoleMenu(surface);
  const row = (label: string) =>
    menu.locator(".control-menu-option").filter({ has: page.getByText(label, { exact: true }) });
  await expect(row("Permissions")).toContainText("Read Only");
  await expect(row("Permissions")).not.toHaveAttribute("title", /Shift\+Tab/);
  await expect(row("Collaboration Mode")).toHaveAttribute("title", /Shift\+Tab/);
  await page.keyboard.press("Escape");

  const permissions = surface.getByRole("button", { name: /^Permissions / });
  const planMode = surface.getByRole("button", { name: "Collaboration Mode Plan" });
  const composer = surface.locator("[data-agent-composer] textarea");
  await composer.click();
  await composer.press("Shift+Tab");
  await expect(planMode).toBeVisible();
  await expect(planMode).toHaveAttribute("title", /Shift\+Tab/);
  await expect(permissions).toHaveCount(0);

  await composer.press("Shift+Tab");
  await expect(planMode).toHaveCount(0);
  await expect(permissions).toHaveCount(0);
});
