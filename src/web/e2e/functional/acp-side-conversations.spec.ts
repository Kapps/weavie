import {
  createAcpSession,
  expectHeaderOnlyCard,
  setFakeAcpMode,
  submitAcpDraft,
} from "../harness/acp-session";
import {
  activeSessionSlot,
  runCommand,
  showParked,
  waitForSessionSwitch,
} from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { pastePng } from "../harness/pasted-image";

test("an unrelated aside opens a fresh session and its replies stay there while main is busy", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "fresh-aside");
  const composer = surface.locator("[data-agent-composer] textarea");
  await submitAcpDraft(surface, "hold");
  await expect(composer).toHaveAttribute("placeholder", "Steer the running turn…");
  await submitAcpDraft(surface, "/aside identify-session");
  const aside = surface.locator(".agent-aside");
  await expect(aside.getByRole("button", { name: "Collapse Aside", exact: true })).toBeVisible();
  await expect(aside).toContainText("session: fake-session-2");

  await aside.getByRole("button", { name: "Reply", exact: true }).click();
  const reply = aside.getByRole("textbox", { name: "Reply to Aside" });
  await reply.fill("another unrelated question");
  await reply.press("Enter");
  await expect(aside).toContainText("echo: another unrelated question");
  await submitAcpDraft(surface, "finish main independently");
  await expect(surface).toContainText("steered: finish main independently");
  await expect(aside).not.toContainText("steered:");
});

test("reloading an aside on a provider without restore leaves its card readable and closes Reply", async ({
  page,
  weavie,
}) => {
  await setFakeAcpMode(page, weavie.home, "minimal-capabilities");
  const surface = await createAcpSession(page, "read-only-aside");
  await submitAcpDraft(surface, "/aside side question");
  const aside = surface.locator(".agent-aside");
  const reply = aside.getByRole("button", { name: "Reply", exact: true });
  await expect(reply).toBeVisible();
  await runCommand(page, "Unload Session");
  await showParked(page);
  await page.locator('.session-chip.unloaded[title^="read-only-aside"]').click();
  await expect(surface.locator("[data-agent-composer]")).toHaveAttribute(
    "data-agent-controls-ready",
    "true",
  );
  await expect(aside).toContainText("echo: side question");
  await expect(reply).toHaveCount(0);
});

for (const { primaryRunning, prompt } of [
  { primaryRunning: false, prompt: "image" },
  { primaryRunning: true, prompt: "image" },
  { primaryRunning: false, prompt: "" },
]) {
  test(`BTW sends ${prompt ? "pasted images" : "an image-only prompt"} ${primaryRunning ? "while the primary runs" : "before the primary starts"}`, async ({
    page,
  }) => {
    const surface = await createAcpSession(page, `acp-side-image-${primaryRunning}`);
    const composer = surface.locator("[data-agent-composer] textarea");
    if (primaryRunning) {
      await submitAcpDraft(surface, "hold");
      await expect(composer).toHaveAttribute("placeholder", "Steer the running turn…");
    }

    const png = await page.evaluate(() => {
      const canvas = document.createElement("canvas");
      canvas.width = 64;
      canvas.height = 64;
      const context = canvas.getContext("2d");
      if (context === null) throw new Error("Canvas is unavailable");
      context.fillStyle = "#e35d37";
      context.fillRect(0, 0, canvas.width, canvas.height);
      return canvas.toDataURL("image/png").split(",")[1];
    });
    await pastePng(composer, png);
    await expect(surface.locator(".agent-attachment")).toHaveAttribute("title", "ready");
    await submitAcpDraft(surface, `/btw ${prompt}`);

    const aside = surface.locator(".agent-aside");
    await expect(aside).toContainText(prompt ? "image=True" : "echo:");
    const image = aside.locator(".agent-entry-media");
    await expect(image).toBeVisible();
    await expect(image).toHaveJSProperty("naturalWidth", 64);
    await expect(image).toHaveAttribute("src", `data:image/png;base64,${png}`);
    await expect(surface.locator(".agent-attachment")).toHaveCount(0);
    await expect(composer).toHaveValue("");

    if (primaryRunning) {
      await expect(composer).toHaveAttribute("placeholder", "Steer the running turn…");
      await submitAcpDraft(surface, "finish primary independently");
      await expect(surface).toContainText("steered: finish primary independently");
      await expect(surface.locator(".agent-working")).toHaveCount(0);
    }
    await submitAcpDraft(surface, "image");
    await expect(surface).toContainText("image=False");
    await expect(aside).not.toContainText("image=False");
    await expect(surface.locator(".agent-tone-error")).toHaveCount(0);
  });
}

test("the working line names a side conversation that works while main is idle", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "acp-side-working");
  await submitAcpDraft(surface, "/btw hold");
  const working = surface.locator("[data-agent-turn-work] .agent-working");
  await expect(working.locator(".agent-working-label")).toHaveText("Working");
  const card = working.getByRole("button", { name: "BTW" });
  const aside = surface.locator(".agent-aside");
  await card.click();
  await expect(aside).toBeInViewport();
  await page.setViewportSize({ width: 900, height: 420 });
  for (const prompt of ["one", "two", "three"]) {
    await submitAcpDraft(surface, prompt);
    await expect(surface).toContainText(`echo: ${prompt}`);
  }
  await expect(aside).not.toBeInViewport();
  await surface.locator("[data-agent-composer] textarea").focus();
  await runCommand(page, "Jump to Working Card");
  await expect(aside).toBeInViewport();
  await aside.getByRole("button", { name: "Stop" }).click();
  await expect(working).toHaveCount(0);
});

test("BTW stays at its creation point and collapse state through later primary output, side replies, and reopening", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "acp-side-position");
  const composer = surface.locator("[data-agent-composer] textarea");
  await submitAcpDraft(surface, "hold");
  await expect(composer).toHaveAttribute("placeholder", "Steer the running turn…");
  await submitAcpDraft(surface, "/btw explain the side question");
  const aside = surface.locator(".agent-aside");
  await expect(aside).toContainText("echo: explain the side question");
  const conversationId = await aside.getAttribute("data-agent-aside");
  await expect(composer).toHaveAttribute("placeholder", "Steer the running turn…");

  await submitAcpDraft(surface, "primary continues after BTW");
  await expect(surface).toContainText("steered: primary continues after BTW");
  await expect(surface.locator(".agent-working")).toHaveCount(0);
  const rows = surface.locator(".agent-transcript > .agent-virtual-row");
  const expectCreationOrder = async (): Promise<void> => {
    await expect
      .poll(() =>
        rows.evaluateAll((elements) =>
          elements.flatMap((element) => {
            if (element.querySelector(".agent-aside")) return ["BTW"];
            if (element.textContent?.includes("steered: primary continues after BTW")) {
              return ["later primary output"];
            }
            return [];
          }),
        ),
      )
      .toEqual(["BTW", "later primary output"]);
  };
  await expectCreationOrder();

  await aside.getByRole("button", { name: "Reply", exact: true }).click();
  const reply = aside.getByRole("textbox", { name: "Reply to BTW" });
  await reply.fill("one more side detail");
  await reply.press("Enter");
  await expect(aside).toContainText("echo: one more side detail");
  await expectCreationOrder();
  await aside.getByRole("button", { name: "Collapse BTW", exact: true }).click();
  await expect(reply).toBeHidden();
  await expectHeaderOnlyCard(aside);

  await runCommand(page, "Unload Session");
  await showParked(page);
  const unloaded = page.locator('.session-chip.unloaded[title^="acp-side-position"]');
  await expect(unloaded).toBeVisible();
  await unloaded.click();
  await expect(aside).toHaveAttribute("data-agent-aside", conversationId!);
  await expect(aside.getByRole("button", { name: "Expand BTW", exact: true })).toBeVisible();
  await expectCreationOrder();
  // A card reopened collapsed builds its transcript only when it opens.
  await aside.getByRole("button", { name: "Expand BTW", exact: true }).click();
  await expect(aside).toContainText("echo: one more side detail");
  await expect(aside.getByRole("button", { name: "Reply", exact: true })).toBeVisible();
  await expect(surface.locator(".agent-tone-error")).toHaveCount(0);
});

test("multiple BTW threads overlap the primary and route independent replies", async ({ page }) => {
  const surface = await createAcpSession(page, "acp-concurrent-sides");
  const composer = surface.locator("[data-agent-composer] textarea");
  await submitAcpDraft(surface, "hold");
  await expect(composer).toHaveAttribute("placeholder", "Steer the running turn…");

  await submitAcpDraft(surface, "/btw input");
  const first = surface.locator(".agent-aside").nth(0);
  await expect(first).toContainText("Choose a value");
  await submitAcpDraft(surface, "/btw input");
  const second = surface.locator(".agent-aside").nth(1);
  await expect(second).toContainText("Choose a value");
  await expect(composer).toHaveAttribute("placeholder", "Steer the running turn…");

  await second.locator(".agent-choice-row", { hasText: "Two" }).click();
  await expect(second).toContainText("input: two");
  await expect(first.locator(".agent-choice-row", { hasText: "One" })).toBeVisible();
  await second.getByRole("button", { name: "Reply", exact: true }).click();
  const secondReply = second.getByRole("textbox", { name: "Reply to BTW" });
  await secondReply.fill("identify-session");
  await secondReply.press("Enter");
  await expect(second).toContainText("session: fake-fork-fake-session-3");

  await first.locator(".agent-choice-row", { hasText: "One" }).click();
  await expect(first).toContainText("input: one");
  await expect(first).not.toContainText("input: two");
  await expect(second).not.toContainText("input: one");
  await first.getByRole("button", { name: "Reply", exact: true }).click();
  const firstReply = first.getByRole("textbox", { name: "Reply to BTW" });
  await firstReply.fill("identify-session");
  await firstReply.press("Enter");
  await expect(first).toContainText("session: fake-fork-fake-session-2");

  await submitAcpDraft(surface, "finish primary independently");
  await expect(surface).toContainText("steered: finish primary independently");
  await expect(first).not.toContainText("steered:");
  await expect(second).not.toContainText("steered:");
  await expect(surface.locator(".agent-working")).toHaveCount(0);
  await expect(surface.locator(".agent-tone-error")).toHaveCount(0);
});

test("BTW collapse and nested history expansion preserve per-thread state across session switches", async ({
  page,
}) => {
  const initialSlot = await activeSessionSlot(page);
  const surface = await createAcpSession(page, "acp-side-history");
  const acpSlot = await activeSessionSlot(page);
  await submitAcpDraft(surface, "/btw rich");
  const aside = surface.locator(".agent-aside");
  await expect(aside).toContainText("rich response");
  const activity = aside.locator(".agent-entry-activity").first();
  await activity.locator("summary").click();
  const progress = activity.locator(".agent-activity-step", { hasText: "progress Task list" });
  await progress.getByText("show output", { exact: true }).click();
  await expect(progress.locator(".agent-tool-output")).toContainText("Inspect");
  await aside.getByRole("button", { name: "Reply", exact: true }).click();
  const reply = aside.getByRole("textbox", { name: "Reply to BTW" });
  await reply.fill("draft belongs to this thread");

  await aside.getByRole("button", { name: "Collapse BTW", exact: true }).click();
  await expect(reply).toBeHidden();
  await expect(progress).toBeHidden();
  await aside.getByRole("button", { name: "Expand BTW", exact: true }).click();
  await expect(reply).toHaveValue("draft belongs to this thread");
  await expect(progress.locator(".agent-tool-output")).toContainText("Inspect");
  await reply.focus();
  await reply.press("Alt+b");
  await expect(aside.getByRole("button", { name: "Expand BTW", exact: true })).toBeVisible();
  await page.locator(`.session-chip[data-session-slot="${initialSlot}"]`).click();
  await waitForSessionSwitch(page, acpSlot);
  await page.locator(`.session-chip[data-session-slot="${acpSlot}"]`).click();
  await waitForSessionSwitch(page, initialSlot);
  await expect(aside.getByRole("button", { name: "Expand BTW", exact: true })).toBeVisible();
  await aside.getByRole("button", { name: "Expand BTW", exact: true }).click();
  await expect(reply).toHaveValue("draft belongs to this thread");
  await expect(activity.locator("details").first()).toHaveAttribute("open", "");
  // Flaked 2026-12-10 20:34 UTC on linux (main push https://github.com/Kapps/weavie/actions/runs/48638875336): the
  // click landed mid-fold while the opening card moved its rows; it now clicks once the fold transition has run.
  await aside.evaluate((card) =>
    Promise.all(
      [...card.querySelectorAll(".agent-card-content")]
        .flatMap((box) => box.getAnimations())
        .map((animation) => animation.finished),
    ),
  );
  await progress.getByText("show output", { exact: true }).click();
  await expect(progress.locator(".agent-tool-output")).toContainText("Inspect");

  await reply.fill("agent-terminal");
  await reply.press("Enter");
  await expect(aside).toContainText("agent terminal finished");
  const commandActivity = aside.locator(".agent-entry-activity").last();
  await commandActivity.locator("summary").click();
  const command = commandActivity.locator(".agent-activity-step", { hasText: "echo hello" });
  await command.getByText("show output", { exact: true }).click();
  await expect(command.locator(".agent-tool-output")).toContainText("hello");
  await expect(progress.locator(".agent-tool-output")).toContainText("Inspect");
});

test("a collapsed BTW keeps a pending request under its header", async ({ page }) => {
  const surface = await createAcpSession(page, "acp-side-pending");
  await submitAcpDraft(surface, "/btw input");
  const aside = surface.locator(".agent-aside");
  const choice = aside.locator(".agent-choice-row", { hasText: "One" });
  await expect(choice).toBeVisible();
  await aside.getByRole("button", { name: "Collapse BTW", exact: true }).click();
  await expect(aside.getByRole("button", { name: "Reply", exact: true })).toBeHidden();
  await expect(choice).toBeVisible();
  await choice.click();
  await expectHeaderOnlyCard(aside);
});
