import { execFileSync } from "node:child_process";
import { appendFile, rm, writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Locator, Page, Route } from "@playwright/test";
import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { openCommandPalette, runCommand } from "../harness/actions";
import { iconsOffText } from "../harness/alignment";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { frames } from "../harness/render-budget";

// A git review's reading order (docs/specs/review-chapters.md): the switch in the review's top bar makes a chapter
// plan on demand, the review reorders into it, and Keep Chapter moves on. The fake agent answers the plan's query
// from a staged file, held back while a hold file exists.
test.use({ inference: "workflow", automaticInference: true });

const FILES = ["alpha.ts", "beta.ts", "gamma.ts"];
const PLAN = {
  chapters: [
    {
      title: "The base everything uses",
      files: [3],
      brief: "Gamma is read by both others. Check its export.",
      concepts: [{ name: "Module", what: "A file with exports.", from: 0 }],
    },
    {
      title: "What builds on it",
      files: [2, 1],
      brief: "Beta and alpha call gamma.",
      concepts: [{ name: "Gamma", what: "The shared export.", from: 1 }],
    },
  ],
};

const git = (cwd: string, ...args: string[]): void => {
  execFileSync(
    "git",
    [
      "-c",
      "user.email=e2e@example.com",
      "-c",
      "user.name=Weavie E2E",
      "-c",
      "commit.gpgsign=false",
      ...args,
    ],
    { cwd, stdio: "ignore" },
  );
};

const fileNames = (page: Page): Promise<string[]> =>
  page.locator(".unified-review-file .unified-review-file-leaf").allTextContents();

async function stageReview(workspace: string): Promise<void> {
  // The staged answer and hold file live in the worktree, where the query runs, without joining the review.
  const exclude = execFileSync(
    "git",
    ["rev-parse", "--path-format=absolute", "--git-path", "info/exclude"],
    { cwd: workspace, encoding: "utf8" },
  ).trim();
  await appendFile(exclude, "inference-*\nrespond-when\nrelease-hold\nfake-session-sequence\n");
  await Promise.all(
    FILES.map((name) => writeFile(join(workspace, name), `export const ${name[0]} = 1;\n`)),
  );
  git(workspace, "add", "-A");
  git(workspace, "commit", "-q", "-m", "three files");
  await Promise.all(
    FILES.map((name) => writeFile(join(workspace, name), `export const ${name[0]} = 2;\n`)),
  );
  await writeFile(join(workspace, "inference-answer.json"), JSON.stringify(PLAN));
}

async function openReview(page: Page, workspace: string): Promise<void> {
  await stageReview(workspace);
  await runCommand(page, "Diff Against HEAD");
  await runCommand(page, "Show Session Overview");
  await expect(page.locator(".review-order-switch")).toBeVisible({ timeout: 30_000 });
}

const section = (page: Page, name: string): Locator =>
  page.locator(".unified-review-file", {
    has: page.locator(".unified-review-file-leaf", { hasText: name }),
  });

/** Opens a review of files of `lines` lines whose first `changed` are changed, with `plan` ready to be asked for. */
async function stageChapters(
  page: Page,
  workspace: string,
  plan: typeof PLAN,
  lines: number,
  changed: number,
): Promise<void> {
  await appendFile(join(workspace, ".git", "info", "exclude"), "inference-*\n");
  const body = (name: string, value: number): string =>
    Array.from(
      { length: lines },
      (_, line) => `export const ${name[0]}${line} = ${line < changed ? value : 0};`,
    ).join("\n");
  await Promise.all(FILES.map((name) => writeFile(join(workspace, name), body(name, 1))));
  git(workspace, "add", "-A");
  git(workspace, "commit", "-q", "-m", "three files");
  await Promise.all(FILES.map((name) => writeFile(join(workspace, name), body(name, 2))));
  await writeFile(join(workspace, "inference-answer.json"), JSON.stringify(plan));
  await runCommand(page, "Diff Against HEAD");
  await runCommand(page, "Show Session Overview");
}

async function showOrder(page: Page, order: string): Promise<void> {
  const button = page.locator(".review-order-switch").getByRole("button", { name: order });
  await button.click();
  await expect(button).toHaveAttribute("aria-pressed", "true");
}

/** Files whose changes are taller than the window, reviewed in `plan`'s chapters in one of the chapter orders. */
async function openLongReview(
  page: Page,
  workspace: string,
  order: string,
  plan: typeof PLAN,
): Promise<void> {
  await stageChapters(page, workspace, plan, 60, 60);
  await showOrder(page, order);
}

test("the order switch makes chapters on demand, shows them, and Keep Chapter moves on", async ({
  page,
  weavie,
}) => {
  test.setTimeout(90_000);
  await writeFile(join(weavie.workspace, "inference-hold"), "");
  await openReview(page, weavie.workspace);
  const order = page.locator(".review-order-switch");
  // The switch is one of the header's controls, centred on the title's line.
  const header = page.locator(".unified-review-header");
  const box = async (selector: string) => (await header.locator(selector).first().boundingBox())!;
  const centre = (b: { y: number; height: number }) => b.y + b.height / 2;
  const control = await box(".review-order-switch");
  expect(
    Math.abs(centre(control) - centre(await box(".unified-review-heading strong"))),
  ).toBeLessThanOrEqual(0.5);
  expect(control.height).toBe((await box(".unified-review-heading")).height);
  expect(await iconsOffText(order)).toEqual([]);
  await expect(order.getByRole("button", { name: "Show Files by Path" })).toHaveAttribute(
    "aria-pressed",
    "true",
  );
  await expect.poll(() => fileNames(page)).toEqual(FILES);

  // Asking shows the wait beside the switch and leaves the review on Files.
  await order.getByRole("button", { name: "Show Chapters" }).click();
  await expect(page.locator(".review-order-status")).toContainText("Making chapters");
  expect(await iconsOffText(order)).toEqual([]);
  await expect(page.getByRole("button", { name: "Stop", exact: true })).toBeVisible();
  await expect(order.getByRole("button", { name: "Show Files by Path" })).toHaveAttribute(
    "aria-pressed",
    "true",
  );

  // The plan lands: the Changes section lists chapters and the diffs follow their order.
  await rm(join(weavie.workspace, "inference-hold"));
  await expect(order.getByRole("button", { name: "Show Chapters" })).toHaveAttribute(
    "aria-pressed",
    "true",
  );
  const rows = page.locator(".unified-review-tree-row.chapter");
  await expect(rows).toHaveText([
    /1\s*The base everything uses\s*0\/1/,
    /2\s*What builds on it\s*0\/2/,
  ]);
  // The reader was at the top: the chapter list is where the file tree was, still on screen.
  await expect(rows.first()).toBeInViewport();
  await expect.poll(() => fileNames(page)).toEqual(["gamma.ts", "beta.ts", "alpha.ts"]);
  const heading = page.locator(".review-chapter-heading").first();
  await expect(heading).toContainText("Gamma is read by both others.");
  await expect(heading.locator(".review-chapter-concept")).toContainText("Module");

  // Keep Chapter keeps the chapter's file and brings the next chapter's heading up.
  await heading.getByRole("button", { name: "Keep Chapter" }).click();
  await expect(rows.first()).toContainText("1/1");
  await expect(heading.getByRole("button", { name: "Next Chapter" })).toBeEnabled();
  await expect(page.locator(".unified-review-file.collapsed .unified-review-file-leaf")).toHaveText(
    "gamma.ts",
  );

  // One Chapter shows only the chosen chapter's files. From a kept chapter, Next Chapter and the Keep Chapter command
  // both move on and change no decision; Files goes back to path order with no new call.
  await order.getByRole("button", { name: "Show One Chapter" }).click();
  for (const next of [
    () => heading.getByRole("button", { name: "Next Chapter" }).click(),
    () => runCommand(page, "Keep Chapter"),
  ]) {
    await rows.first().click();
    await expect.poll(() => fileNames(page)).toEqual(["gamma.ts"]);
    await next();
    await expect.poll(() => fileNames(page)).toEqual(["beta.ts", "alpha.ts"]);
    await expect(rows).toHaveText([/1\/1/, /0\/2/]);
  }
  await order.getByRole("button", { name: "Show Files by Path" }).click();
  await expect.poll(() => fileNames(page)).toEqual(FILES);
});

test("each concept opens its own walkthrough from the aligned review action", async ({
  page,
  weavie,
}) => {
  await createAcpSession(page, "walk-concepts");
  const workspace = sessionWorktrees(weavie.workspace)[0]!;
  await openReview(page, workspace);
  const result = (name: string) =>
    "block:claude:publishWalkthrough:" +
    JSON.stringify({
      id: "read",
      title: name,
      problem: "How is this used?",
      gist: "Read the export.",
      stops: [
        {
          id: "export",
          name: "Export",
          title: "The export",
          lead: "Read gamma.",
          code: [{ path: "gamma.ts", from: 1, to: 1 }],
        },
      ],
    });
  await writeFile(
    join(workspace, "respond-when"),
    JSON.stringify([
      { contains: "Prepare this change for a human reviewer", with: `say:${JSON.stringify(PLAN)}` },
      { contains: 'Concept: "Module"', with: "say:No walkthrough" },
      { contains: 'Concept: "Module"', with: `hold-then:${result("Module walkthrough")}` },
      { contains: 'Concept: "Gamma"', with: result("Gamma walkthrough") },
    ]),
  );
  const order = page.locator(".review-order-switch");
  await order.getByRole("button", { name: "Show Chapters" }).click();
  const concept = (name: string) =>
    page.locator(".review-chapter-concept").filter({
      has: page.locator(".review-chapter-concept-name", { hasText: name }),
    });
  const module = concept("Module");
  const gamma = concept("Gamma");
  const start = (row: ReturnType<typeof concept>) =>
    row.getByRole("button", { name: "Walk Through", exact: true });
  const actionRight = (row: ReturnType<typeof concept>) =>
    row.locator(".review-concept-walkthrough").evaluate((el) => el.getBoundingClientRect().right);
  await expect(start(module)).toBeEnabled();
  expect(await actionRight(module)).toBe(await actionRight(gamma));
  await start(module).click();
  await expect(module.getByRole("status")).toContainText("without publishing");
  await start(module).click();
  await expect(module.getByRole("button", { name: "Generating…" })).toBeDisabled();
  await runCommand(page, "Next Chapter");
  await start(gamma).click();
  const ready = (row: ReturnType<typeof concept>) =>
    row.getByRole("button", { name: "Open walkthrough" });
  await expect(ready(gamma)).toBeEnabled();
  await expect(page.locator("[data-walkthrough-request]")).toHaveCount(2);
  expect(await actionRight(module)).toBe(await actionRight(gamma));
  await ready(gamma).press("Enter");
  await expect(page.locator(".walkthrough-title")).toHaveText("Gamma walkthrough");
  await writeFile(join(workspace, "release-hold"), "");
  await runCommand(page, "Show Session Overview");
  await ready(module).click();
  await expect(page.locator(".walkthrough-title")).toHaveText("Module walkthrough");
});

test.describe("Walkthrough requests", () => {
  test.use({
    fakeScript: {
      steps: [
        { op: "mcp", tool: "setSetting", args: { key: "agent.allowAllPermissions", value: false } },
      ],
    },
  });
  test("a walkthrough request keeps its permission, retry and published reader on one card", async ({
    page,
    weavie,
  }) => {
    const surface = await createAcpSession(page, "walkthrough-request");
    const worktree = sessionWorktrees(weavie.workspace)[0]!;
    await openReview(page, worktree);
    const answer = (contains: string, instruction: string) =>
      writeFile(join(worktree, "respond-when"), JSON.stringify([{ contains, with: instruction }]));
    const walkthroughPrompt = "Publish a walkthrough of one concept";
    await answer("Group its files into chapters", `say:${JSON.stringify(PLAN)}`);
    await page.getByRole("button", { name: "Show Chapters" }).click();
    const walk = page
      .locator(".review-chapter-concept", { hasText: "Module" })
      .getByRole("button", { name: "Walk Through" });
    await expect(walk).toBeEnabled();
    await answer(walkthroughPrompt, "permission");
    await walk.click();

    const card = surface.locator("[data-walkthrough-request]");
    const strip = surface.getByRole("toolbar", { name: "Cards" });
    const request = strip.getByRole("button", { name: "Module", exact: true });
    const head = card.getByRole("button", { name: "Collapse Module" });
    await expect(card.getByRole("status")).toHaveText("Needs input");
    await expect(card).not.toContainText("Publish a walkthrough of one concept");
    await request.click();
    await expect(head).toBeFocused();
    await head.click();
    await expect(request).toHaveCount(0);
    await card.getByRole("button", { name: "Allow", exact: true }).click();
    await expect(card).toContainText("finished without publishing");
    await card.getByRole("button", { name: "Expand Module" }).click();
    await writeFile(
      join(weavie.home, ".weavie", "keybindings.json"),
      JSON.stringify([
        { key: "alt+shift+j", command: "weavie.agent.jumpToWorking" },
        {
          key: "alt+shift+k",
          command: "weavie.agent.jumpToWorking",
          args: { rowId: "another-card" },
        },
      ]),
    );
    await expect(request).toHaveAttribute("title", "Show walkthrough request (Alt+Shift+J)");
    await request.press("Alt+Shift+j");
    await expect(head).toBeFocused();
    await submitAcpDraft(surface, "/btw hold");
    const aside = surface.locator(".agent-aside");
    const stop = aside.getByRole("button", { name: "Stop" });
    await expect(stop).toBeVisible();
    await request.press("Alt+Shift+j");
    await expect(head).toBeFocused();
    await request.focus();
    await runCommand(page, "Jump to Working Card");
    await expect(head).toBeFocused();
    await stop.click();
    await aside.getByRole("button", { name: /^Collapse / }).click();
    await head.click();
    const published = {
      id: "module",
      title: "What gamma exports",
      problem: "Where does the shared value come from?",
      gist: "Gamma exports a value that its consumers can import.",
      stops: [
        {
          id: "declaration",
          name: "Declaration",
          title: "The exported value",
          lead: "Read the declaration.",
          code: [{ path: "gamma.ts", from: 1, to: 1 }],
        },
      ],
    };
    await answer(
      walkthroughPrompt,
      `hold-then:block:claude:publishWalkthrough:${JSON.stringify(published)}`,
    );
    await card.getByRole("button", { name: "Try again" }).click();
    await expect(card.getByRole("status")).toHaveText("Generating…");
    await card.getByRole("button", { name: "Expand Module" }).focus();
    await runCommand(page, "Toggle Walkthrough Details");
    const details = card.getByRole("button", { name: "Details", exact: true });
    await expect(details).toHaveAttribute("aria-expanded", "true");
    await expect(card).toContainText("Publish a walkthrough of one concept");
    await card.getByRole("button", { name: "View conversation" }).click();
    await expect(page.locator(".editor-agent-view")).toContainText(
      "Publish a walkthrough of one concept",
    );
    await details.click();
    await expect(details).toHaveAttribute("aria-expanded", "false");
    await request.click();
    await expect(head).toBeFocused();
    await writeFile(join(worktree, "release-hold"), "");
    await expect(card).toHaveCount(1);
    await expect(card.getByRole("status")).toHaveText("1 stop");
    await expect(card.locator(".agent-card-label")).toHaveText(published.title);
    await expect(card).toContainText(published.gist);
    await runCommand(page, "Open Card in Tab");
    await expect(page.locator(".walkthrough-title")).toHaveText(published.title);
    await card.getByRole("button", { name: "Open walkthrough", exact: true }).click();
    await expect(page.locator(".walkthrough-title")).toHaveText(published.title);
    await card.getByRole("button", { name: "Open", exact: true }).click();
    await expect(page.locator(".editor-tab", { hasText: published.title })).toHaveCount(1);
    await page.reload();
    await expect(card).toHaveCount(1);
    await expect(card).toContainText(published.gist);
    await expect(surface.locator("[data-strip-card]")).toHaveCount(1);
    await details.click();
    await card.getByRole("button", { name: "View conversation" }).click();
    await expect(page.locator(".editor-agent-view")).toBeVisible();
    await strip.getByRole("button", { name: published.title, exact: true }).click();
    await expect(page.locator(".walkthrough-title")).toHaveText(published.title);
    await expect(page.locator(".editor-tab", { hasText: published.title })).toHaveCount(1);
  });
});

test("stopping leaves the review on files and says nothing; a refused plan says why", async ({
  page,
  weavie,
}) => {
  test.setTimeout(90_000);
  await writeFile(join(weavie.workspace, "inference-hold"), "");
  await openReview(page, weavie.workspace);
  const order = page.locator(".review-order-switch");

  await order.getByRole("button", { name: "Show Chapters" }).click();
  await page.getByRole("button", { name: "Stop", exact: true }).click();
  await expect(page.locator(".review-order-status")).toHaveCount(0);
  await expect(order.getByRole("button", { name: "Show Files by Path" })).toHaveAttribute(
    "aria-pressed",
    "true",
  );

  // A plan that leaves a file out is refused whole.
  await rm(join(weavie.workspace, "inference-hold"));
  await writeFile(
    join(weavie.workspace, "inference-answer.json"),
    JSON.stringify({ chapters: [{ ...PLAN.chapters[0], files: [1] }] }),
  );
  await order.getByRole("button", { name: "Show Chapters" }).click();
  await expect(page.locator(".review-order-status.failure")).toContainText("unplaced");
  await expect.poll(() => fileNames(page)).toEqual(FILES);
});

for (const order of ["Show Chapters", "Show One Chapter"]) {
  test(`${order}: finishing a chapter's last file moves on like Keep Chapter, and undo comes back`, async ({
    page,
    weavie,
  }) => {
    test.setTimeout(90_000);
    const errors: string[] = [];
    page.on("pageerror", (error) => errors.push(String(error)));
    await openLongReview(page, weavie.workspace, order, PLAN);
    const toolbar = page.locator(".unified-review-controls");
    const reading = page.locator(".review-chapter-bar-title");
    const heading = page.locator(".review-chapter-heading h2", { hasText: "What builds on it" });
    const gamma = section(page, "gamma.ts");
    await page.locator(".unified-review-tree-row.chapter").first().click();
    await gamma.locator(".view-line").first().click();

    for (const finish of [
      () => toolbar.locator(".weavie-inline-accept").click(),
      () => gamma.getByTitle(/^Keep File/).click(),
    ]) {
      await finish();
      await expect(reading).toHaveText("What builds on it");
      await expect(heading).toBeInViewport();
      await expect(page.locator(".unified-review-tree-row.chapter").first()).toContainText("1/1");
      await runCommand(page, "Undo Keep (Review)");
      await expect(reading).toHaveText("The base everything uses");
      await expect(gamma.locator(".view-line").first()).toBeInViewport();
    }

    // The file steps cross chapters both ways.
    const name = toolbar.locator(".weavie-inline-stack-name");
    await toolbar.getByTitle(/^Next file/).click();
    await expect(name).toHaveText("beta.ts");
    // A palette opened before the step has landed keeps the keyboard.
    await toolbar.getByTitle(/^Previous file/).click();
    await openCommandPalette(page);
    await expect(name).toHaveText("gamma.ts");
    await expect(gamma.locator(".view-line").first()).toBeInViewport();
    await frames(page, 5);
    await expect(page.locator(".tb-omnibar-input")).toBeFocused();

    // Reverting finishes a chapter too.
    await runCommand(page, "Revert Change");
    await expect(reading).toHaveText("What builds on it");
    await expect(heading).toBeInViewport();
    await expect(
      page.locator(".toast", { hasText: "This file is no longer in the review" }),
    ).toHaveCount(0);
    expect(errors).toEqual([]);
  });
}

for (const order of ["Show Chapters", "Show One Chapter"]) {
  test(`${order}: finishing the last chapter goes back to the file an earlier one has left`, async ({
    page,
    weavie,
  }) => {
    test.setTimeout(60_000);
    await openLongReview(page, weavie.workspace, order, PLAN);
    const reading = page.locator(".review-chapter-bar-title");
    const name = page.locator(".unified-review-controls .weavie-inline-stack-name");
    const gamma = section(page, "gamma.ts");
    const wentBack = async (): Promise<void> => {
      await expect(reading).toHaveText("The base everything uses");
      await expect(name).toHaveText("gamma.ts");
      await expect(gamma.locator(".unified-review-file-name")).toBeInViewport();
    };
    await page.locator(".unified-review-tree-row.chapter").nth(1).click();
    await section(page, "beta.ts")
      .getByTitle(/^Keep File/)
      .click();
    await expect(name).toHaveText("alpha.ts");
    // Its editor has the keyboard, so the change commands reach it.
    await expect(section(page, "alpha.ts").locator(".monaco-editor.focused")).toBeVisible();
    await runCommand(page, "Keep Change");
    await wentBack();

    // Keep Chapter goes back too, from beta, which is already reviewed.
    await runCommand(page, "Undo Keep (Review)");
    await expect(name).toHaveText("alpha.ts");
    await page.getByTitle(/^Previous Chapter/).click();
    await expect(reading).toHaveText("The base everything uses");
    await page.getByTitle(/^Next Chapter/).click();
    await expect(reading).toHaveText("What builds on it");
    await page.locator(".review-chapter-bar").getByRole("button", { name: "Keep Chapter" }).click();
    await wentBack();
  });
}

test("a file that moves as the review reorders still takes the review's commands", async ({
  page,
  weavie,
}) => {
  test.setTimeout(60_000);
  await stageChapters(page, weavie.workspace, PLAN, 60, 60);
  // A key at once: gamma mounts moments later, and this has to put it first, and alpha last, before it does.
  await expect(section(page, "alpha.ts").locator(".view-line").first()).toBeAttached();
  await page
    .locator(".review-order-switch")
    .getByRole("button", { name: "Show Chapters" })
    .press("Enter");
  const name = page.locator(".unified-review-controls .weavie-inline-stack-name");
  const chapter = page.locator(".unified-review-tree-row.chapter").nth(1);
  await chapter.click();
  await expect(name).toHaveText("beta.ts");
  await expect(section(page, "beta.ts").locator(".monaco-editor.focused")).toBeVisible();
  await page.getByTitle(/^Next file/).click();
  await expect(name).toHaveText("alpha.ts");
  await runCommand(page, "Keep Change");
  await expect(chapter).toContainText("1/2");
});

test("a short chapter, and a file in one, open as high as the review can scroll and stay there", async ({
  page,
  weavie,
}) => {
  test.setTimeout(60_000);
  await stageChapters(page, weavie.workspace, PLAN, 12, 1);
  await showOrder(page, "Show One Chapter");
  const reading = page.locator(".review-chapter-bar-title");
  const scrolled = (): Promise<{ at: number; end: number }> =>
    page
      .locator(".unified-review-diffs [role=scrollbar][aria-valuemax]")
      .first()
      .evaluate((bar) => ({ at: Number(bar.ariaValueNow), end: Number(bar.ariaValueMax) }));
  const opened = async (title: string, files: string[]): Promise<void> => {
    await expect(reading).toHaveText(title);
    // A file has its real height once its lines show.
    for (const name of files)
      await expect(section(page, name).locator(".view-line").last()).toBeVisible();
    await expect.poll(async () => (await scrolled()).end - (await scrolled()).at).toBe(0);
  };
  await page.locator(".unified-review-tree-row.chapter").first().click();
  await section(page, "gamma.ts")
    .getByTitle(/^Keep File/)
    .click();
  await opened("What builds on it", ["beta.ts", "alpha.ts"]);

  await runCommand(page, "Undo Keep (Review)");
  await expect(reading).toHaveText("The base everything uses");
  await page.getByTitle(/^Next Chapter/).click();
  await page.locator(".review-chapter-bar").getByRole("button", { name: "Keep Chapter" }).click();
  await opened("The base everything uses", ["gamma.ts"]);

  // Once it has landed, an agent's edit makes the review longer and leaves the reader where they are.
  await frames(page, 5);
  const { at, end } = await scrolled();
  await appendFile(join(weavie.workspace, "gamma.ts"), "\nexport const more = 1;".repeat(25));
  await expect.poll(async () => (await scrolled()).end).toBeGreaterThan(end + 200);
  await frames(page, 5);
  expect((await scrolled()).at).toBe(at);
});

test("keeping a file that isn't the one being read finishes its chapter, though the click takes no focus", async ({
  page,
  weavie,
}) => {
  test.setTimeout(60_000);
  const [first, second] = PLAN.chapters;
  await openLongReview(page, weavie.workspace, "Show One Chapter", {
    chapters: [
      { ...first!, files: [2, 1] },
      { ...second!, files: [3] },
    ],
  });
  // A click in Safari doesn't focus the button, and neither does a dispatched one.
  const keepFile = (name: string) =>
    section(page, name)
      .getByTitle(/^Keep File/)
      .dispatchEvent("click");
  const reading = page.locator(".unified-review-controls .weavie-inline-stack-name");
  await section(page, "beta.ts").locator(".view-line").first().click();
  await keepFile("beta.ts");
  await expect(reading).toHaveText("alpha.ts");
  await page
    .locator(".unified-review-controls")
    .getByTitle(/^Previous file/)
    .click();
  await expect(reading).toHaveText("beta.ts");
  await keepFile("alpha.ts");
  await expect(page.locator(".review-chapter-bar-title")).toHaveText(second!.title);
  await expect.poll(() => fileNames(page)).toEqual(["gamma.ts"]);
});

test("a long review scrolls in chapter order, pins the chapter being read, and raises no page error", async ({
  page,
  weavie,
}) => {
  test.setTimeout(90_000);
  const errors: string[] = [];
  page.on("pageerror", (error) => errors.push(String(error)));
  await openLongReview(page, weavie.workspace, "Show Chapters", PLAN);
  const order = page.locator(".review-order-switch");
  await expect.poll(() => fileNames(page)).toContain("gamma.ts");

  // Wheeling moves the review, and past the overview the bar names the chapter being read.
  const top = (): Promise<number> =>
    page.locator(".session-overview").evaluate((element) => element.getBoundingClientRect().top);
  // Separate turns of the wheel, each let to settle, as a hand gives them.
  const wheel = async (): Promise<void> => {
    await page.locator(".unified-review-diffs").hover();
    for (let step = 0; step < 6; step++) {
      await page.mouse.wheel(0, 300);
      await page.waitForTimeout(250);
    }
  };
  const before = await top();
  await expect(page.locator(".review-chapter-bar-title")).toHaveText("The base everything uses");
  await wheel();
  await expect.poll(top).toBeLessThan(before - 150);

  // Next Chapter brings the second chapter's heading up, and the bar follows.
  await runCommand(page, "Next Chapter");
  await expect(page.locator(".review-chapter-bar-title")).toHaveText("What builds on it");
  await expect(
    page.locator(".review-chapter-heading", { hasText: "Beta and alpha call gamma." }),
  ).toBeInViewport();

  // Back in Files order the review still scrolls.
  await order.getByRole("button", { name: "Show Files by Path" }).click();
  await expect.poll(() => fileNames(page)).toContain("alpha.ts");
  await runCommand(page, "Show Session Overview");
  await expect.poll(top).toBeGreaterThan(0);
  const filesTop = await top();
  await wheel();
  await expect.poll(top).toBeLessThan(filesTop - 150);
  expect(errors).toEqual([]);
});

test("a plan that waited for the reader is shown where they are, without moving the review", async ({
  page,
  weavie,
}) => {
  test.setTimeout(90_000);
  await writeFile(join(weavie.workspace, "inference-hold"), "");
  await openReview(page, weavie.workspace);
  const order = page.locator(".review-order-switch");
  const top = (): Promise<number> =>
    page.locator(".session-overview").evaluate((element) => element.getBoundingClientRect().top);

  await order.getByRole("button", { name: "Show Chapters" }).click();
  await expect(page.locator(".review-order-status")).toContainText("Making chapters");
  await page.locator(".unified-review-diffs").hover();
  await page.mouse.wheel(0, 300);
  await rm(join(weavie.workspace, "inference-hold"));
  await expect(page.locator(".review-order-status")).toHaveText("Chapters ready");
  await expect(order.getByRole("button", { name: "Show Files by Path" })).toHaveAttribute(
    "aria-pressed",
    "true",
  );
  await page.mouse.wheel(0, -2000);
  await expect.poll(top).toBeGreaterThan(0);

  // Asking shows the chapters; the review keeps the reader at the overview, with the chapter list on screen.
  await order.getByRole("button", { name: "Show Chapters" }).click();
  const rows = page.locator(".unified-review-tree-row.chapter");
  await expect(rows.first()).toBeInViewport();
  await expect(page.locator(".session-overview")).toBeInViewport();
});

test("the overview of a review tab that loaded late selects no file, so chapters start at the first", async ({
  page,
  weavie,
}) => {
  test.setTimeout(90_000);
  // A tab whose code lands after the diff opened saves a place there, which Show Session Overview must not restore.
  const chunk = Promise.withResolvers<Route>();
  await page.route(/\/assets\/ReviewTab-[^/]+\.js$/, (route) => chunk.resolve(route));
  await stageReview(weavie.workspace);
  await runCommand(page, "Diff Against HEAD");
  await (await chunk.promise).continue();
  await expect(page.locator(".unified-review-file-leaf").first()).toBeVisible({ timeout: 30_000 });
  await runCommand(page, "Show Session Overview");

  await page.locator(".review-order-switch").getByRole("button", { name: "Show Chapters" }).click();
  await expect(page.locator(".review-chapter-bar-title")).toHaveText("The base everything uses");
  await expect(page.locator(".unified-review-tree-row.chapter").first()).toBeInViewport();
});
