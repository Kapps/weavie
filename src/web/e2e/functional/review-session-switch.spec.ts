import { execFileSync } from "node:child_process";
import { mkdirSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { createSessionInRepo } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { createInfraRepo } from "../harness/git-workspace";

// Each switch unmounts review editors at a new scroll depth; the review leaves with its session and still closes.
test("Review Changes stays with its session across switches and still closes", async ({
  page,
  weavie,
}) => {
  const errors: string[] = [];
  page.on("pageerror", (error) => errors.push(String(error)));
  const git = (...args: string[]) =>
    execFileSync("git", ["-c", "commit.gpgsign=false", ...args], { cwd: weavie.workspace });
  git("checkout", "-q", "-b", "feature/many-files");
  mkdirSync(join(weavie.workspace, "many"));
  const lines = Array.from({ length: 30 }, (_, line) => `export const v${line} = ${line};`);
  for (let i = 0; i < 40; i++)
    writeFileSync(join(weavie.workspace, `many/file-${i}.ts`), `${lines.join("\n")}\n`);
  git("add", "-A");
  git("commit", "-q", "-m", "Add many files");
  const review = page.locator(".unified-review");
  const reviewTab = page.locator(".editor-tab", { hasText: "Review Changes" });
  await page.getByRole("button", { name: /^Review Branch\b/ }).click();
  await expect(review.locator(".view-line").first()).toBeVisible();
  const repo = createInfraRepo(weavie.workspace);
  await createSessionInRepo(page, { branch: "e2e/deploy", provider: "claude", repo });

  const chips = page.locator(".session-chip");
  for (let round = 1; round <= 6; round++) {
    await chips.nth(0).click();
    await expect(review.locator(".view-line").first()).toBeVisible();
    const box = (await review.boundingBox())!;
    await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
    await page.mouse.wheel(0, 400 * round);
    if (round % 2 === 0) await page.mouse.click(box.x + box.width / 2, box.y + box.height / 2);
    await chips.nth(1).click();
    await expect(chips.nth(1)).toHaveClass(/\bactive\b/);
    await expect(review).toBeHidden();
    await expect(reviewTab).toHaveCount(0);
  }

  await chips.nth(0).click();
  await expect(reviewTab).toHaveCount(1);
  await page.locator(".editor-review-close").click();
  await expect(review).toHaveCount(0);
  await expect(reviewTab).toHaveCount(0);
  expect(errors).toEqual([]);
});
