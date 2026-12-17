import type { Locator, Page } from "@playwright/test";
import { createAcpSession } from "../harness/acp-session";
import { runCommand } from "../harness/actions";
import { expect, test } from "../harness/fixtures";

// A session's model is its own through the whole stack: a pick in one session leaves the others and new ones alone,
// a saved role reaches another session only when picked there, and Make Default changes what new sessions start on.

const role = (page: Page): Locator => page.locator(".agent-status-role:visible");

async function pickFromRoleMenu(page: Page, label: string): Promise<void> {
  await role(page).click();
  await page
    .locator(".agent-role-menu .control-menu-option")
    .filter({ has: page.getByText(label, { exact: true }) })
    .click();
}

async function switchTo(page: Page, branch: string): Promise<void> {
  await page.locator(`.session-chip[title^="${branch} —"]`).click();
  await expect(page.locator(`.session-chip.active[title^="${branch} —"]`)).toBeVisible();
}

test("a model pick, a saved role and the default each reach only the sessions they should", async ({
  page,
}) => {
  await createAcpSession(page, "feat/one");
  await expect(role(page)).toHaveText("Alpha");

  await pickFromRoleMenu(page, "Model");
  await page.getByRole("listbox", { name: "Model" }).getByRole("option", { name: "Beta" }).click();
  await expect(role(page)).toHaveText("Beta");
  await expect(role(page).locator(".change-mark")).toBeVisible();

  await runCommand(page, "Save Agent Role");
  const name = page.getByRole("textbox", { name: "Role name" });
  await name.fill("My Setup");
  await page.locator(".agent-role-name").getByRole("button", { name: "Save" }).click();
  await expect(page.locator(".agent-role-name [role=alert]")).toContainText("use lowercase words");
  await expect(name).toHaveValue("My Setup");
  await name.fill("quick");
  await name.press("Enter");
  await expect(role(page)).toHaveText("Beta (quick)");
  await expect(role(page).locator(".change-mark")).toHaveCount(0);

  // A session started afterwards is on the agent's own model: the pick stayed in the first.
  await createAcpSession(page, "feat/two");
  await expect(role(page)).toHaveText("Alpha");
  await pickFromRoleMenu(page, "quick");
  await expect(role(page)).toHaveText("Beta (quick)");

  await pickFromRoleMenu(page, "Make quick the default");
  await expect(page.locator(".toast", { hasText: "sessions will use Beta" })).toBeVisible();
  await createAcpSession(page, "feat/three");
  await expect(role(page)).toHaveText("Beta (quick)");
  await role(page).click();
  await expect(
    page
      .locator(".agent-role-menu .control-menu-option", { hasText: "quick" })
      .locator(".control-menu-star"),
  ).toBeVisible();
  await page.keyboard.press("Escape");

  await switchTo(page, "feat/one");
  await expect(role(page)).toHaveText("Beta (quick)");
});

test("an edited setup becomes the default without changing its role", async ({ page }) => {
  await createAcpSession(page, "feat/edited");
  await pickFromRoleMenu(page, "Save as role…");
  const form = page.locator(".agent-role-name");
  await form.getByRole("textbox").fill("builder");
  await form.getByRole("button", { name: "Save" }).click();
  await expect(role(page)).toHaveText("Alpha (builder)");
  await pickFromRoleMenu(page, "Model");
  await page.getByRole("listbox", { name: "Model" }).getByRole("option", { name: "Beta" }).click();
  await expect(role(page)).toHaveText("Beta (builder)");
  await pickFromRoleMenu(page, "Fast");
  await expect(page.locator(".agent-status-on")).toBeVisible();
  await pickFromRoleMenu(page, "Make default");
  await expect(page.locator(".toast", { hasText: /sessions will use Beta.*Fast/ })).toBeVisible();
  await pickFromRoleMenu(page, "Reset to builder");
  await expect(role(page)).toHaveText("Alpha (builder)");
  await page.locator(".session-rail-add").click();
  const inbox = page.locator(".session-inbox");
  await inbox.getByRole("combobox", { name: "Agent provider" }).selectOption("fake-acp");
  await inbox.getByRole("button", { name: /^Model Beta · Fast/ }).click();
  const defaults = page
    .getByRole("listbox", { name: "Model" })
    .getByRole("option", { selected: true });
  await expect(defaults.locator(".control-menu-star")).toBeVisible();
  await expect(defaults).toContainText("Beta · Fast");
  await page.keyboard.press("Escape");
  await inbox.getByRole("textbox", { name: "Branch for the new session" }).fill("feat/inherited");
  await inbox.getByRole("button", { name: "Start", exact: true }).click();
  await expect(inbox).toBeHidden();
  await expect(role(page)).toHaveText("Beta");
  await role(page).click();
  const menu = page.locator(".agent-role-menu");
  await expect(menu.locator(".control-menu-star")).toHaveCount(1);
  await expect(menu.getByRole("option", { selected: true })).toContainText(/DefaultBeta.*Fast/);
  await expect(menu.getByRole("option", { name: /Fast On/ })).toBeVisible();
  await page.keyboard.press("Escape");
  await switchTo(page, "feat/edited");
  await expect(role(page)).toHaveText("Alpha (builder)");
});
