import type { Locator } from "@playwright/test";
import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { runCommand } from "../harness/actions";
import { heardWords } from "../harness/agent-pane";
import { iconsOffText } from "../harness/alignment";
import { expect, test } from "../harness/fixtures";

test("a BTW at rest plays its latest reply from beside Reply, in its card, by command and in its tab", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "btw-play");
  await submitAcpDraft(surface, "main anchor");
  const results = surface.locator(".agent-entry-result").last();
  await expect(results).toContainText("echo: main anchor");

  await submitAcpDraft(surface, "/btw First side answer.");
  const aside = surface.locator(".agent-aside");
  const row = aside.locator(".agent-aside-reply-row");
  const play = row.getByRole("button", { name: "Play Results", exact: true });
  await expect(play).toBeVisible();
  await row.getByRole("button", { name: "Reply", exact: true }).click();
  await aside
    .getByRole("textbox", { name: "Reply to BTW" })
    .fill(
      "Plain words last.\n\n| cell | other |\n|---|---|\n| tabled | x |\n\nThen `coded` and more.",
    );
  await page.keyboard.press("Enter");
  await expect(aside.locator("table")).toBeVisible();
  await expect(play).toBeVisible();

  // Play sits on the row's right edge: level with the Reply label, and under the head's Open icon.
  const centre = (locator: Locator) =>
    locator.evaluate((element) => {
      // A label's centre is its text's; an icon's is its box's.
      const range = document.createRange();
      range.selectNodeContents(element);
      const box = (element instanceof SVGElement ? element : range).getBoundingClientRect();
      return { x: box.left + box.width / 2, y: box.top + box.height / 2 };
    });
  const icon = await centre(play.locator("svg"));
  const label = await centre(row.getByRole("button", { name: "Reply", exact: true }));
  const open = await centre(
    aside.getByRole("button", { name: "Open", exact: true }).locator("svg"),
  );
  expect(Math.abs(icon.y - label.y)).toBeLessThanOrEqual(0.5);
  expect(Math.abs(icon.x - open.x)).toBeLessThanOrEqual(0.5);
  expect(await iconsOffText(aside.locator(".agent-card-head"))).toEqual([]);

  const hearing = heardWords(page, ".agent-aside .agent-play-band", 3000);
  const band = row.locator(".agent-play-band");
  const transcript = aside.locator(".agent-aside-transcript");
  const before = await aside.boundingBox();
  await play.click();
  await expect(band).toHaveCount(1);
  await expect(transcript).toHaveCSS("opacity", "0.15");
  expect(await aside.boundingBox()).toEqual(before);
  const heard = await hearing;
  // The latest reply's prose alone: no earlier reply, table or code.
  expect(heard).toContain("Plain");
  expect(heard).toContain("Then");
  expect(heard).not.toContain("First");
  expect(heard).not.toContain("tabled");
  expect(heard).not.toContain("coded");
  // The stream ended on its own, and the card is as it was.
  await expect(band).toHaveCount(0);
  await expect(transcript).toHaveCSS("opacity", "1");

  // Play Results plays the side conversation the user is in, and the main Results once they leave it.
  await aside.locator(".agent-entry-text").first().click();
  await runCommand(page, "Play Results");
  await expect(band).toHaveCount(1);
  await expect(results.locator(".agent-play-band")).toHaveCount(0);
  await page.keyboard.press("x");
  await expect(band).toHaveCount(0);
  await submitAcpDraft(surface, "main again");
  await expect(results).toContainText("echo: main again");
  await results.locator(".agent-entry-main").click();
  await runCommand(page, "Play Results");
  await expect(results.locator(".agent-play-band")).toHaveCount(1);
  await page.keyboard.press("x");

  // With its reply box open the side conversation shows no Play: the command plays Results, and owes it nothing.
  await row.getByRole("button", { name: "Reply", exact: true }).click();
  await surface.locator("[data-agent-composer] textarea").focus();
  await runCommand(page, "Play Results");
  await expect(results.locator(".agent-play-band")).toHaveCount(1);
  await page.keyboard.press("x");
  await aside.getByRole("button", { name: "Cancel", exact: true }).click();
  await expect(play).toBeVisible();
  await expect(band).toHaveCount(0);

  // Its tab plays it the same way.
  await aside.getByRole("button", { name: "Open", exact: true }).click();
  const tab = page.locator(".editor-agent-view");
  await expect(tab).toContainText("Plain words last.");
  await tab.getByRole("button", { name: "Play Results", exact: true }).click();
  await expect(tab.locator(".agent-aside-reply-row .agent-play-band")).toHaveCount(1);
  await expect(band).toHaveCount(0);
  await page.keyboard.press("Escape");
  await expect(tab.locator(".agent-play-band")).toHaveCount(0);
});
