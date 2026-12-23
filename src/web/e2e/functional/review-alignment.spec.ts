import { execFileSync } from "node:child_process";
import type { Locator } from "@playwright/test";
import { iconsOffText, offCentre } from "../harness/alignment";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { jumpToReviewFile, openPullRequest } from "../harness/review";

// Everything in a row of the review tab sits on the row's centre. See docs/concepts/design-system.md, Alignment.

test.use({ prScenario: true });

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

  const tree = sessionWorktrees(weavie.workspace).find((path) => path.endsWith("pr-branch"))!;
  execFileSync("git", ["reset", "-q", "--hard", "HEAD~1"], { cwd: tree });
  await expectCentred(page.locator(".review-notice"));

  await page.locator(".finish-review-button").click();
  const verdict = page.locator(".finish-review-verdict").first();
  await expect(verdict).toBeVisible();
  expect(await iconsOffText(verdict)).toEqual([]);
});
