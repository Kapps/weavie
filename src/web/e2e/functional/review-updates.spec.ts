import { execFileSync } from "node:child_process";
import { renameSync } from "node:fs";
import { readFile, writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Page } from "@playwright/test";
import { runCommand } from "../harness/actions";
import { iconsOffText } from "../harness/alignment";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { jumpToReviewFile, openPullRequest } from "../harness/review";

// The bars over a review whose pull request or base moved on. See docs/specs/open-pr.md and review-state.md.

test.use({ prScenario: true });

const git = (cwd: string, ...args: string[]): string =>
  execFileSync("git", ["-c", "commit.gpgsign=false", ...args], { cwd, encoding: "utf8" }).trim();

const bar = (page: Page) => page.locator(".review-notice");
const pull = (page: Page) => bar(page).getByRole("button", { name: /^Pull New Commits/ });

/** Opens PR #101 and returns its session's worktree, which is at the pull request's head. */
async function openAtHead(page: Page, workspace: string): Promise<string> {
  await openPullRequest(page);
  await expect(page.locator(".session-overview-sha").first()).toBeVisible();
  await expect(bar(page)).toHaveCount(0);
  return sessionWorktrees(workspace).find((path) => path.endsWith("pr-branch"))!;
}

test("a review behind its pull request says so, and Pull brings it up to date", async ({
  page,
  weavie,
}) => {
  const tree = await openAtHead(page, weavie.workspace);
  const head = git(tree, "rev-parse", "HEAD");

  git(tree, "reset", "-q", "--hard", "HEAD~1");
  await expect(bar(page)).toHaveText("1 new commit");
  expect(await iconsOffText(bar(page))).toEqual([]);

  await pull(page).click();
  await expect(bar(page)).toHaveCount(0);
  expect(git(tree, "rev-parse", "HEAD")).toBe(head);
  expect(git(tree, "branch", "--show-current")).toBe("pr-branch");
});

test("a pull that would overwrite an uncommitted edit names the file and keeps it", async ({
  page,
  weavie,
}) => {
  const tree = await openAtHead(page, weavie.workspace);
  const [changed] = git(tree, "diff", "--name-only", "HEAD~1", "HEAD").split("\n");
  git(tree, "reset", "-q", "--hard", "HEAD~1");
  const behind = git(tree, "rev-parse", "HEAD");
  const file = join(tree, changed!);
  await writeFile(file, "my edit\n");

  await expect(bar(page)).toHaveText("1 new commit");
  await pull(page).click();
  await expect(
    page.locator(".toast", {
      hasText: `Couldn't pull PR #101: it changes files with uncommitted edits: ${changed}`,
    }),
  ).toBeVisible();
  expect(await readFile(file, "utf8")).toBe("my edit\n");
  expect(git(tree, "rev-parse", "HEAD")).toBe(behind);
  await expect(bar(page)).toHaveText("1 new commit");
});

test("local commits show only beside new ones, and hold Pull back", async ({ page, weavie }) => {
  const tree = await openAtHead(page, weavie.workspace);
  const sha = page.locator(".session-overview-byline .session-overview-sha");

  git(tree, "commit", "-q", "--allow-empty", "-m", "mine");
  await expect(sha).toHaveText(git(tree, "rev-parse", "--short=7", "HEAD"));
  await expect(bar(page)).toHaveCount(0);

  git(tree, "reset", "-q", "--hard", "HEAD~2");
  await expect(bar(page)).toHaveText("1 new commit");
  git(tree, "commit", "-q", "--allow-empty", "-m", "mine");
  await expect(bar(page)).toHaveText("1 new commit · 1 local commit");
  await expect(
    bar(page).getByTitle("Push or rebase your local commits before pulling"),
  ).toBeDisabled();
});

test("a check that fails says why until it works again, and closes until a new failure", async ({
  page,
  weavie,
}) => {
  await openAtHead(page, weavie.workspace);
  const origin = join(weavie.workspace, "..", "origin");
  const gone = join(weavie.workspace, "..", "gone");
  const failed = bar(page).filter({ hasText: "Couldn't check for updates" });
  await jumpToReviewFile(page, "hello.ts");
  const first = page.locator(".unified-review-file", { hasText: "hello.ts" }).first();
  await expect(first).toBeInViewport();
  const top = async (): Promise<number> => Math.round((await first.boundingBox())!.y);
  const reading = await top();

  renameSync(origin, gone);
  await runCommand(page, "Check for Review Updates");
  await expect(failed).toHaveText(/does not appear to be a git repository$/);
  expect(await iconsOffText(bar(page))).toEqual([]);
  await expect.poll(top).toBe(reading);

  await failed.getByTitle("Dismiss").click();
  await expect(bar(page)).toHaveCount(0);
  await runCommand(page, "Check for Review Updates");
  await expect
    .poll(() => weavie.log().match(/command weavie\.review\.checkUpdates failed/g)?.length)
    .toBe(2);
  await expect(bar(page)).toHaveCount(0);

  renameSync(gone, origin);
  await runCommand(page, "Check for Review Updates");
  await expect(page.locator(".toast", { hasText: "Fetched origin/main." })).toBeVisible();
  renameSync(origin, gone);
  await runCommand(page, "Check for Review Updates");
  await expect(failed).toBeVisible();

  renameSync(gone, origin);
  await failed.getByTitle("Check for Review Updates").click();
  await expect(bar(page)).toHaveCount(0);
  await expect.poll(top).toBe(reading);
});
