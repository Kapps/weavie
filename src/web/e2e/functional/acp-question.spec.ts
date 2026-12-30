import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { runCommand } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";

const question =
  "Given that distinction, what should “Current” show? Actual message replies will stay visible in either case.";
const notice = "Codex keeps working while you answer. Your answer continues the conversation.";
const second = "All thinking since my latest message, as in mockup C";

test("title-only ACP choices show their question and retain the answer through history reload", async ({
  page,
}, testInfo) => {
  const surface = await createAcpSession(page, "question-history");
  await runCommand(page, "Toggle Fullscreen Pane");
  await submitAcpDraft(surface, "input-question");
  const card = surface.locator(".agent-entry-question");
  await expect(card.locator(".agent-question-title")).toHaveText(question);
  await expect(card.getByText(notice, { exact: true })).toHaveCount(1);
  await expect(card.locator(".agent-question-description")).toHaveCount(0);
  for (const width of [1400, 390]) {
    await page.setViewportSize({ width, height: 850 });
    if (width === 390) await page.getByRole("button", { name: "Agent", exact: true }).click();
    for (const colorScheme of ["light", "dark"] as const) {
      await page.emulateMedia({ colorScheme });
      await expect(page.locator("html")).toHaveAttribute("data-theme-type", colorScheme);
      await expect(card).toBeVisible();
      const cardBounds = await card.boundingBox();
      const bodyBounds = await surface.locator(".agent-body").boundingBox();
      expect(cardBounds!.x).toBeGreaterThanOrEqual(bodyBounds!.x);
      expect(cardBounds!.x + cardBounds!.width).toBeLessThanOrEqual(
        bodyBounds!.x + bodyBounds!.width,
      );
      const fits = await card.locator(".agent-choice-row").evaluateAll((rows) =>
        rows.every((row) => {
          const label = row.querySelector(".agent-choice-label")!;
          const range = document.createRange();
          range.selectNodeContents(label);
          const text = range.getBoundingClientRect();
          const bounds = row.getBoundingClientRect();
          return (
            text.left >= bounds.left && text.right <= bounds.right && text.bottom <= bounds.bottom
          );
        }),
      );
      expect(fits).toBe(true);
      // Typing unmarks the default row; the same font keeps its text from rewrapping and moving the box.
      const defaultRow = card.locator(".agent-choice-row").first();
      const font = () => defaultRow.evaluate((row) => getComputedStyle(row).font);
      const marked = await font();
      const box = card.getByRole("textbox", { name: "Other answer" });
      await box.fill("Keep both");
      await expect(defaultRow).not.toHaveClass(/default/);
      expect(await font()).toBe(marked);
      await box.fill("");
      await card.screenshot({ path: testInfo.outputPath(`question-${width}-${colorScheme}.png`) });
    }
  }
  await card.locator(".agent-choice-row", { hasText: second }).click();
  await expect(surface.locator(".agent-markdown").last()).toContainText(second);
  // At this width the folded answer wraps, and its row holds every line.
  const row = (await card.locator(".agent-request-details > summary").boundingBox())!;
  const answer = (await card.locator(".agent-answer-label").boundingBox())!;
  expect(answer.y + answer.height).toBeLessThanOrEqual(row.y + row.height);
  await card.screenshot({ path: testInfo.outputPath("answer-390.png") });
  await page.setViewportSize({ width: 1400, height: 850 });
  await card.locator(".agent-request-details > summary").click();
  await expect(card.locator(".agent-question-title")).toHaveText(question);
  await expect(card.locator(".agent-input-choice.chosen")).toContainText(second);
  await expect(card.getByText(notice, { exact: true })).toHaveCount(1);

  await page.reload();
  await expect(card.locator(".agent-request-details > summary")).toBeVisible();
  await card.locator(".agent-request-details > summary").click();
  await expect(card.locator(".agent-question-title")).toHaveText(question);
  await expect(card.locator(".agent-input-choice.chosen")).toContainText(second);
  await expect(card.getByText(notice, { exact: true })).toHaveCount(1);
});

test("ACP custom answers submit by Send and Enter and choices use their rebound shortcut", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "question-answers");
  const pending = surface.locator(".agent-entry-question.agent-entry-waiting");
  const box = pending.getByRole("textbox", { name: "Other answer" });
  for (const method of ["Send", "Enter"]) {
    await submitAcpDraft(surface, "input-question");
    const answer = `Keep both in a compact history via ${method}`;
    await box.fill(answer);
    if (method === "Send") await pending.getByRole("button", { name: "Send", exact: true }).click();
    else await box.press("Enter");
    await expect(surface.locator(".agent-markdown").last()).toContainText(answer);
    await expect(pending).toHaveCount(0);
  }

  await writeFile(
    join(weavie.home, ".weavie", "keybindings.json"),
    JSON.stringify([
      { key: "alt+2", command: "-weavie.agent.answerByIndex" },
      {
        key: "alt+shift+2",
        command: "weavie.agent.answerByIndex",
        args: { index: 2 },
        when: "agentFocused && agentChoicePending",
      },
    ]),
  );
  await submitAcpDraft(surface, "input-question");
  await expect(pending.locator(".agent-choice-row").nth(1)).toHaveAttribute(
    "title",
    /Alt\+Shift\+2/,
  );
  await surface.locator("[data-agent-composer] textarea").focus();
  await page.keyboard.press("Alt+Shift+2");
  await expect(surface.locator(".agent-markdown").last()).toContainText(second);
  await expect(pending).toHaveCount(0);
});

test("a long typed answer shows in full while typed and reads in the question's font once answered", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "long-answer");
  await submitAcpDraft(surface, "input-question");
  const card = surface.locator(".agent-entry-question");
  const box = card.getByRole("textbox", { name: "Other answer" });
  const field = card.locator(".agent-answer-box");
  const send = card.getByRole("button", { name: "Send", exact: true });
  const oneLine = (await field.boundingBox())!.height;
  expect(oneLine).toBe((await send.boundingBox())!.height);

  const long = "Keep every reply visible and fold the work between them into one line. "
    .repeat(4)
    .trim();
  await box.fill(long);
  await box.press("Shift+Enter");
  const lastLine =
    "Second line keeps MY_LONG_CONFIGURATION_OPTION_FOR_EVERY_WORKSPACE_ON_THIS_MACHINE";
  await box.pressSequentially(lastLine);
  const hidden = await box.evaluate((element) => element.scrollHeight - element.clientHeight);
  expect(hidden).toBe(0);
  expect((await field.boundingBox())!.height).toBeGreaterThan(2 * oneLine);
  await box.press("Enter");

  await card.locator(".agent-request-details > summary").click();
  const chosen = card.locator(".agent-input-choice.chosen > span");
  expect(await chosen.innerText()).toBe(`${long}\n${lastLine}`);
  const textRight = await chosen.evaluate((element) => {
    const range = document.createRange();
    range.selectNodeContents(element);
    return range.getBoundingClientRect().right;
  });
  const cardBox = (await card.boundingBox())!;
  expect(textRight).toBeLessThanOrEqual(cardBox.x + cardBox.width);
  const font = (element: Element) => getComputedStyle(element).fontFamily;
  expect(await chosen.evaluate(font)).toBe(
    await card.locator(".agent-question-title").evaluate(font),
  );
});

test("returning to the agent pane puts typing in the composer while a question waits", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "question-focus");
  await submitAcpDraft(surface, "input-question");
  const box = surface.getByRole("textbox", { name: "Other answer" });
  const composer = surface.locator("[data-agent-composer] textarea");
  await expect(box).toBeVisible();
  await composer.fill("draft");
  await page.keyboard.press("Control+2");
  await expect(composer).not.toBeFocused();
  await page.keyboard.press("Control+1");
  await page.keyboard.type(" follow-up");
  await expect(composer).toHaveValue("draft follow-up");
  await expect(box).toHaveValue("");
});

test("a long question renders as markdown between its title and options at card width", async ({
  page,
}, testInfo) => {
  const surface = await createAcpSession(page, "question-long");
  await runCommand(page, "Toggle Fullscreen Pane");
  await submitAcpDraft(surface, "input-question-long");
  const card = surface.locator(".agent-entry-question");
  const prompt = card.locator(".agent-question-prompt");
  await expect(card.locator(".agent-question-title")).toHaveText("Publish?");
  await expect(prompt.locator("h2")).toHaveText(["What happened", "Steps to reproduce"]);
  await expect(prompt.locator("ol > li")).toHaveCount(2);
  await expect(prompt.locator("code", { hasText: "## Expected" })).toBeVisible();
  await expect(prompt.locator('a[data-agent-kind="file"]')).toHaveCount(1);
  await card.screenshot({ path: testInfo.outputPath("question-long.png") });

  // The pending card reads at the transcript's size: its title, markdown and options all share it.
  const { sizes, prose } = await card.evaluate((element) => {
    const probe = element.appendChild(document.createElement("span"));
    probe.style.font = "var(--font-prose)";
    const prose = getComputedStyle(probe).fontSize;
    probe.remove();
    const selectors = [".agent-question-title", "p", "h2", "li", "code", "pre code"];
    selectors.push(".agent-choice-label");
    return {
      prose,
      sizes: selectors.map(
        (selector) => getComputedStyle(element.querySelector(selector)!).fontSize,
      ),
    };
  });
  expect(new Set(sizes)).toEqual(new Set([prose]));

  const titleBox = (await card.locator(".agent-question-title").boundingBox())!;
  const promptBox = (await prompt.boundingBox())!;
  const optionBox = (await card.locator(".agent-choice-row").first().boundingBox())!;
  // The prompt hangs 4px under its title and 14px over the options, whatever block it starts or ends with.
  expect(promptBox.y - (titleBox.y + titleBox.height)).toBeCloseTo(4, 0);
  expect(optionBox.y - (promptBox.y + promptBox.height)).toBeCloseTo(14, 0);
  expect(promptBox.width).toBeCloseTo(optionBox.width, 0);
  // The 400-character code line scrolls inside the prompt; the card and its buttons keep their width.
  const cardBox = (await card.boundingBox())!;
  const actionsBox = (await card.locator(".agent-question-actions").boundingBox())!;
  expect(actionsBox.x + actionsBox.width).toBeLessThanOrEqual(cardBox.x + cardBox.width);
  expect(optionBox.x + optionBox.width).toBeLessThanOrEqual(cardBox.x + cardBox.width);

  await card.locator(".agent-choice-row", { hasText: "Edit first" }).click();
  await card.locator(".agent-request-details > summary").click();
  await expect(prompt.locator("h2")).toHaveCount(2);
});

test.describe("with activity folded", () => {
  test.use({ progressDisplay: "folded" });
  test("a reply to a choice stays visible through later work and reload", async ({
    page,
    weavie,
  }) => {
    const surface = await createAcpSession(page, "parallel-question");
    const workspace = sessionWorktrees(weavie.workspace)[0]!;
    await writeFile(join(workspace, "hold-parallel-tools"), "");
    await submitAcpDraft(surface, "input-with-parallel-tool");
    await surface.locator(".agent-entry-question").getByText("Two", { exact: true }).click();
    await expect(surface.locator(".agent-answer-summary")).toHaveText("Two");
    const reply = surface.getByText("input: two", { exact: true });
    await expect(reply).toBeVisible();
    await writeFile(join(workspace, "release-parallel-tools"), "");
    await expect(surface).toContainText("Parallel command completed");
    const work = surface.locator(".agent-updates-toggle");
    await expect(work).toHaveAttribute("aria-expanded", "false");
    await expect(reply).toBeVisible();
    await page.reload();
    await expect(work).toHaveAttribute("aria-expanded", "false");
    await expect(reply).toBeVisible();
  });
});
