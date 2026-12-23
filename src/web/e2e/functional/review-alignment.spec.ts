import { execFileSync } from "node:child_process";
import { readFile, writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Locator } from "@playwright/test";
import { iconsOffText, offCentre } from "../harness/alignment";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { jumpToReviewFile, openPullRequest } from "../harness/review";

// Everything in a row of the review tab sits on the row's centre. See docs/concepts/design-system.md, Alignment.

test.use({ prScenario: true });

const centre = async (box: Locator): Promise<number> => {
  const { y, height } = (await box.boundingBox())!;
  return y + height / 2;
};

/** Icons, buttons and badges on the row's centre, and the capitals of its text on the icons'. */
async function expectCentred(rows: Locator): Promise<void> {
  await expect(rows.first()).toBeVisible();
  for (const row of await rows.all()) {
    expect(await offCentre(row)).toEqual([]);
    expect(await iconsOffText(row)).toEqual([]);
  }
}

test("everything in a row of the review tab is centred", async ({ page, weavie }) => {
  await openPullRequest(page);
  await expectCentred(page.locator(".editor-tabs"));
  await expectCentred(page.locator(".pane-head"));
  await expectCentred(page.locator(".session-overview-row"));
  await expectCentred(page.locator(".session-overview-heading"));
  const toolbar = page.locator(".weavie-inline-toolbar .ui-button");
  await expectCentred(toolbar);

  await jumpToReviewFile(page, "feature.ts");
  await expect(page.locator(".unified-review-identity")).toBeVisible();
  await expectCentred(page.locator(".unified-review-header"));
  await expectCentred(page.locator(".unified-review-file-header"));
  await expectCentred(page.locator(".weavie-pr-comment-meta"));
  await expectCentred(page.locator(".weavie-pr-summary"));
  await expectCentred(page.locator(".weavie-inline-newfile"));

  // An edit to the commented line gives its card a note, with the card's tools on the same row.
  const tree = sessionWorktrees(weavie.workspace).find((path) => path.endsWith("pr-branch"))!;
  const hello = join(tree, "hello.ts");
  await writeFile(hello, (await readFile(hello, "utf8")).replace("Hi there", "Howdy"));
  const noted = page.locator(".weavie-pr-card", { has: page.locator(".weavie-pr-context") });
  await expectCentred(noted.locator(".weavie-pr-context"));
  await noted.hover();
  await expect
    .poll(async () => centre(noted.locator(".weavie-pr-thread-actions")))
    .toBe(await centre(noted.locator(".weavie-pr-context")));

  execFileSync("git", ["reset", "-q", "--hard", "HEAD~1"], { cwd: tree });
  await expectCentred(page.locator(".review-notice"));

  await page.locator(".finish-review-button").click();
  const verdict = page.locator(".finish-review-verdict").first();
  await expect(verdict).toBeVisible();
  expect(await iconsOffText(verdict)).toEqual([]);
});
