import { openCommandPalette, openFile, runCommand } from "../harness/actions";
import { expect, test } from "../harness/fixtures";

// Reads the rendered editor font size: Monaco stamps `font-size` onto each `.view-line`, so the computed
// value is the real on-screen pixel size, not just a setting.
async function editorFontSize(page: import("@playwright/test").Page): Promise<number> {
  return page
    .locator(".monaco-editor .view-line")
    .first()
    .evaluate((el) => Number.parseFloat(getComputedStyle(el).fontSize));
}

// Explicit font commands still adjust baseline editor typography independently of page zoom.
test("font-size commands are discoverable and resize the editor live", async ({ page }) => {
  await test.step("commands are discoverable under View", async () => {
    await openCommandPalette(page);
    await page.locator(".tb-omnibar-input").fill(">font size");

    for (const title of ["Increase Font Size", "Decrease Font Size", "Reset Font Size"]) {
      const row = page.locator(".tb-omnibar-row", { hasText: title }).first();
      await expect(row).toBeVisible();
      await expect(row).toContainText("View");
    }
  });
  await page.keyboard.press("Escape");

  await openFile(page, "hello.ts");
  await expect(page.locator(".monaco-editor .view-line").first()).toBeVisible();

  const initial = 16; // the default font.size
  // Poll: Monaco can re-render the line between visibility and the style read, detaching the sampled
  // element mid-read (getComputedStyle on a detached node yields "" → NaN).
  await expect.poll(() => editorFontSize(page)).toBe(initial);

  // Increase three times: the rendered editor font must grow.
  for (let i = 0; i < 3; i++) {
    await runCommand(page, "Increase Font Size");
  }
  await expect(async () => {
    expect(await editorFontSize(page)).toBe(initial + 3);
  }).toPass({ timeout: 5000 });

  // Decrease once: it shrinks back by a pixel.
  await runCommand(page, "Decrease Font Size");
  await expect(async () => {
    expect(await editorFontSize(page)).toBe(initial + 2);
  }).toPass({ timeout: 5000 });

  // Reset returns to the default.
  await runCommand(page, "Reset Font Size");
  await expect(async () => {
    expect(await editorFontSize(page)).toBe(initial);
  }).toPass({ timeout: 5000 });
});

// Browser page zoom runs outside the DOM. Even a focused editor must leave its chords uncanceled.
test("the editor yields page zoom to the browser", async ({ page }) => {
  await openFile(page, "hello.ts");
  const line = page.locator(".monaco-editor .view-line").first();
  await line.click();
  const canceled = await line.evaluate((el) =>
    ["=", "+", "-", "0"].map((key) => {
      const mac = /Mac/.test(navigator.platform);
      const event = new KeyboardEvent("keydown", {
        key,
        ctrlKey: !mac,
        metaKey: mac,
        shiftKey: key === "+",
        bubbles: true,
        cancelable: true,
      });
      (document.activeElement ?? el).dispatchEvent(event);
      return event.defaultPrevented;
    }),
  );
  expect(canceled).toEqual([false, false, false, false]);
  await expect(line).toHaveCSS("font-size", "16px");
});
