import { expect, type Locator, type Page } from "@playwright/test";
import { openFile, runCommand } from "./actions";
import type { FakeStep } from "./fake-claude";

// Drives a real APPLIED change (the post-turn review surface), unlike the openDiff proposal seam diff.spec.ts
// uses. The change tracker is hook-driven, so an applied edit is three steps: PreToolUse snapshots the on-disk
// baseline, the write lands the new content, PostToolUse records it. `{{WORKSPACE}}` resolves in the fake to
// the session worktree. Compose several for a multi-file review.
export function appliedEdit(relPath: string, content: string): FakeStep[] {
  const file = `{{WORKSPACE}}/${relPath}`;
  const hook = (event: "PreToolUse" | "PostToolUse"): FakeStep => ({
    op: "hook",
    request: {
      hook_event_name: event,
      tool_name: "Edit",
      tool_input: { file_path: file },
      cwd: "{{WORKSPACE}}",
    },
  });
  return [hook("PreToolUse"), { op: "edit", path: file, content }, hook("PostToolUse")];
}

/** The review strip's segment for a repo-relative path; clicking it jumps the review to that file. */
export function reviewFileSegment(scope: Page | Locator, path: string): Locator {
  return scope.locator(`.unified-review-map-file[title^="${path} +"]`);
}

/** Jumps the review to `name` from the overview's Changes tree; the keyboard reaches a row below the fold. */
export async function jumpToReviewFile(page: Page, name: string): Promise<void> {
  await page.locator(".unified-review-tree-row", { hasText: name }).focus();
  await page.keyboard.press("Enter");
}

/** Waits for the open review to be the one `label` names, as "vs HEAD" or "PR #101". */
export async function expectReviewLabel(page: Page, label: string): Promise<void> {
  await expect
    .poll(() => page.evaluate(() => window.__WEAVIE_REVIEW__?.label), { timeout: 20_000 })
    .toBe(label);
}

/** The open review hint popover. */
export const hintPopover = (page: Page): Locator => page.locator(".weavie-hint-hover");

/** Opens the scenario's PR #101, which lands on its session overview in the unified review. */
export async function openPullRequest(page: Page): Promise<void> {
  await runCommand(page, "Open Pull Request…");
  await expect(page.locator(".pr-suggestion-number", { hasText: "#101" })).toBeVisible();
  await page.locator(".session-prompt-input").press("Enter");
  await expect(page.locator(".unified-review .session-overview")).toBeVisible({ timeout: 20_000 });
}

/** Opens the scenario's PR #101, then opens `file` under its review. */
export async function openPullRequestFile(page: Page, file: string): Promise<void> {
  await openPullRequest(page);
  await openFile(page, file);
  await expect(page.locator(".weavie-inline-toolbar")).toBeVisible();
}
