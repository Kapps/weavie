import { expect, test } from "../harness/fixtures";

test("application menus support keyboard traversal, shortcuts, submenus, and dispatch", async ({
  page,
}) => {
  await test.step("keyboard traversal opens, switches, and dismisses menus", async () => {
    const file = page.getByRole("menuitem", { name: "File", exact: true });
    await file.focus();
    await file.press("ArrowRight");
    await expect(page.getByRole("menuitem", { name: "Go", exact: true })).toBeFocused();

    await page.keyboard.press("ArrowDown");
    await expect(page.getByRole("menu")).toBeVisible();
    await page.keyboard.press("ArrowRight");
    await expect(page.getByRole("menuitem", { name: "View", exact: true })).toHaveAttribute(
      "aria-expanded",
      "true",
    );
    await page.keyboard.press("Escape");
    await expect(page.getByRole("menu")).toBeHidden();
    await expect(page.getByRole("menuitem", { name: "View", exact: true })).toBeFocused();
  });

  const modifier = process.platform === "darwin" ? "⌘" : "Ctrl";
  const file = page.getByRole("menuitem", { name: "File", exact: true });
  await file.click();
  await file.click();
  await expect(file).toHaveAttribute("aria-expanded", "false");
  await expect(page.getByRole("menu")).toBeHidden();

  for (const label of ["File", "Go", "View", "Run"]) {
    const topLevel = page.getByRole("menuitem", { name: label, exact: true });
    await topLevel.click();
    await expect(topLevel).toHaveAttribute("aria-expanded", "true");
    await expect(page.getByRole("menu")).toBeVisible();
    if (label === "Go") {
      await expect(page.getByRole("menuitem", { name: /^Go Back/ })).toBeDisabled();
      await expect(page.getByRole("menuitem", { name: /^Next Session/ })).toBeDisabled();
    }
  }

  const diff = page.getByRole("menuitem", { name: "Diff", exact: true });
  await expect(diff).toBeVisible();
  await diff.click();
  const review = page.getByRole("menuitem", { name: /^Review Changes/ });
  await expect(review).toBeDisabled();
  await expect(review.locator(".context-menu-keys")).toHaveText(`${modifier}+Shift+U`);
  await expect(page.getByRole("menuitem", { name: /^Close Diff/ })).toBeDisabled();

  await page.getByRole("menuitem", { name: "Compare", exact: true }).click();
  const diffAgainst = page.getByRole("menuitem", { name: /^Diff Against…/ });
  await expect(diffAgainst).toBeVisible();
  await expect(diffAgainst.locator(".context-menu-keys")).toHaveText(`${modifier}+Shift+D`);
  await page.getByRole("menuitem", { name: "Diff Against HEAD", exact: true }).click();
  await expect(page.locator(".toast", { hasText: "No changes against 'HEAD'" })).toBeVisible({
    timeout: 30_000,
  });

  await page.getByRole("menuitem", { name: "View", exact: true }).click();
  await page.getByRole("menuitem", { name: /^Find in Files/ }).click();
  await expect(page.locator(".search-panel")).toBeVisible();

  await page.getByRole("menuitem", { name: "View", exact: true }).click();
  await page.getByRole("menuitem", { name: "Appearance", exact: true }).click();
  const increase = page.getByRole("menuitem", { name: /^Increase Font Size/ });
  await expect(increase).toBeVisible();
  await expect(increase.locator(".context-menu-keys")).toHaveCount(0);
  await expect(page.getByRole("menuitem", { name: /^Zoom In/ })).toHaveCount(0);
  await page.getByRole("menuitem", { name: /^Select Color Theme/ }).click();
  await expect(page.getByRole("dialog", { name: "Select Color Theme" })).toBeVisible();
});
