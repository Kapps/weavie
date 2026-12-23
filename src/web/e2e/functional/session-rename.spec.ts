import { createAcpSession } from "../harness/acp-session";
import { runCommand } from "../harness/actions";
import { expect, test } from "../harness/fixtures";

test("a session is renamed from its menu and the palette, and an emptied name goes back to the branch", async ({
  page,
}) => {
  await createAcpSession(page, "feature/front-door");
  const chip = page.locator(".session-chip.active");
  const dialog = page.getByRole("dialog", { name: "Rename session" });
  const name = dialog.getByRole("textbox", { name: "Name" });

  await chip.click({ button: "right" });
  await page.getByRole("menuitem", { name: "Rename…" }).click();
  await expect(name).toBeFocused();
  await expect(name).toHaveValue("front door");
  await expect(dialog).toContainText("Branch: feature/front-door");
  // The current name is selected, so typing replaces it.
  await page.keyboard.type("Reception desk");
  await page.keyboard.press("Enter");
  await expect(dialog).toBeHidden();
  await expect(chip.locator(".session-chip-words")).toHaveText("Reception desk");
  await expect(chip).toHaveAttribute("title", /^Reception desk · feature\/front-door — /);

  await page.reload();
  await expect(chip.locator(".session-chip-words")).toHaveText("Reception desk");

  await runCommand(page, "Rename Session…");
  await expect(name).toHaveValue("Reception desk");
  await name.fill("");
  await expect(name).toHaveAttribute("placeholder", "front door");
  await page.keyboard.press("Escape");
  await expect(dialog).toBeHidden();
  await expect(chip.locator(".session-chip-words")).toHaveText("Reception desk");

  await runCommand(page, "Rename Session…");
  await name.fill("");
  await dialog.getByRole("button", { name: "Rename" }).click();
  await expect(dialog).toBeHidden();
  await expect(chip.locator(".session-chip-words")).toHaveText("front door");
  await expect(chip).toHaveAttribute("title", /^feature\/front-door — /);
});
