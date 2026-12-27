import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { openFile, runCommand } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees, ZOOM_IMAGE_SRC } from "../harness/git-workspace";

// A 2×1 PNG.
const PNG = Buffer.from(
  "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAYAAAD0In+KAAAADklEQVR4nGP4z8AAQv8BD/kD/YURmXYAAAAASUVORK5CYII=",
  "base64",
);

test("clicking a reply image opens its displayed pixels and dragging attaches a crop @cross", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "agent-images");
  const file = join(sessionWorktrees(weavie.workspace)[0]!, "shot.png");
  await writeFile(file, PNG);

  await submitAcpDraft(surface, "![the shot](shot.png)");

  const image = surface.locator(".agent-image img");
  await expect(image).toHaveAttribute("alt", "the shot");
  await expect(image).toHaveAttribute("src", /^blob:/);
  await expect
    .poll(() => image.evaluate((element: HTMLImageElement) => element.naturalWidth))
    .toBe(2);
  // The image reserves a fixed-height frame while its reply renders.
  await expect
    .poll(() => surface.locator(".agent-image").evaluate((element) => element.clientHeight))
    .toBe(240);
  // The image fills that frame and never sets its own height.
  const drawn = (await image.boundingBox())!;
  expect(drawn.height).toBe(240);
  // The file tab observing the replacement proves the watcher has invalidated the cached bytes.
  await openFile(page, "shot.png");
  const fileImage = page.locator(".editor-media img");
  await expect(fileImage).toHaveJSProperty("naturalWidth", 2);
  await writeFile(file, Buffer.from(ZOOM_IMAGE_SRC.split(",")[1]!, "base64"));
  await expect(fileImage).toHaveJSProperty("naturalWidth", 200);

  const lightbox = page.getByRole("dialog", { name: "Zoomed embed" });
  await image.click();
  await expect(lightbox.locator("img")).toHaveAttribute("src", (await image.getAttribute("src"))!);
  await expect(lightbox.locator("img")).toHaveJSProperty("naturalWidth", 2);
  await page.keyboard.press("+");
  await expect(lightbox).toContainText("drag to pan");
  await page.keyboard.press("ArrowRight");
  await expect(lightbox).toContainText("drag to pan");
  await page.keyboard.press("Escape");
  const opener = surface.getByRole("button", { name: "the shot" });
  await expect(opener).toBeFocused();
  await opener.press("Enter");
  await lightbox.locator("img").click();
  await expect(lightbox).toBeVisible();

  // Inside the viewer frame but outside this tiny image: a pan survives, a click dismisses.
  await page.keyboard.press("+");
  const frame = (await lightbox.locator(".embed-lightbox-body").boundingBox())!;
  const x = frame.x + 30;
  const y = frame.y + 30;
  await page.mouse.move(x, y);
  await page.mouse.down();
  await page.mouse.move(x + 60, y + 20, { steps: 4 });
  await page.mouse.up();
  await expect(lightbox).toBeVisible();
  await page.mouse.click(x, y);
  await expect(lightbox).toHaveCount(0);
  await expect(opener).toBeFocused();

  // A remounted image can measure zero before layout; these points stay inside its 240px frame.
  await image.dragTo(image, {
    sourcePosition: { x: 24, y: 80 },
    targetPosition: { x: 120, y: 160 },
  });
  await expect(
    surface.locator("[data-agent-composer] .agent-attachment:not(.agent-attachment-selection)"),
  ).toHaveCount(1);
  await expect(lightbox).toHaveCount(0);

  const attachment = surface.getByRole("button", { name: "Pasted attachment" });
  await attachment.click();
  await expect(lightbox.locator("img")).toHaveAttribute("alt", "Pasted attachment");
  await page.keyboard.press("Escape");
  await surface.locator("[data-agent-composer] textarea").focus();
  await runCommand(page, "View Agent Image");
  await expect(lightbox.locator("img")).toHaveAttribute("alt", "Pasted attachment");
  await page.keyboard.press("Escape");
  await surface.getByRole("button", { name: "Remove attachment" }).click();
  await expect(attachment).toHaveCount(0);
  await submitAcpDraft(surface, "Updated [![new shot](shot.png)](notes.txt)");
  const linked = surface.getByRole("link", { name: "new shot" }).getByRole("img");
  await expect(linked).toHaveJSProperty("naturalWidth", 200);
  await linked.click();
  await expect(lightbox.locator("img")).toHaveJSProperty("naturalWidth", 200);
  await expect(page.locator(".editor-tab", { hasText: "notes.txt" })).toHaveCount(0);
});

test("viewing an image from the fullscreen agent pane stays on the agent pane", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "agent-image-fullscreen");
  await writeFile(join(sessionWorktrees(weavie.workspace)[0]!, "shot.png"), PNG);
  await openFile(page, "notes.txt");
  await submitAcpDraft(surface, "![the shot](shot.png)");
  await expect(surface.getByAltText("the shot")).toHaveJSProperty("naturalWidth", 2);
  await surface.locator("[data-agent-composer] textarea").focus();
  await runCommand(page, "Toggle Fullscreen Pane");
  const agent = page.locator(".agent-surface");
  const editor = page.locator(".editor-surface");
  await expect(editor).toBeHidden();

  const opener = agent.getByRole("button", { name: "the shot" });
  const viewer = page.getByRole("dialog", { name: "Zoomed embed" });
  await opener.click();
  await expect(viewer).toBeFocused();
  await expect(agent).toBeVisible();
  await expect(agent).toHaveClass(/\bactive\b/);
  await expect(editor).toBeHidden();
  await page.keyboard.press("Escape");
  await expect(viewer).toHaveCount(0);
  await expect(opener).toBeFocused();
  await expect(editor).toBeHidden();
});

test("View Agent Image follows the transcript viewport", async ({ page, weavie }) => {
  const surface = await createAcpSession(page, "agent-image-viewport");
  await writeFile(join(sessionWorktrees(weavie.workspace)[0]!, "shot.png"), PNG);
  const spacer = Array.from({ length: 40 }, (_, i) => `Paragraph ${i + 1}`).join("\n\n");
  await submitAcpDraft(surface, `say:![First](shot.png)\n\n${spacer}\n\n![Last](shot.png)`);
  const first = surface.getByAltText("First");
  const last = surface.getByAltText("Last");
  await expect(last).toHaveJSProperty("naturalWidth", 2);
  await first.scrollIntoViewIfNeeded();
  await expect(first).toBeInViewport();
  await expect(last).not.toBeInViewport();
  await runCommand(page, "View Agent Image");
  await expect(page.getByRole("dialog", { name: "Zoomed embed" }).locator("img")).toHaveAttribute(
    "alt",
    "First",
  );
});

test("View Agent Image explains an empty pane and ignores a folded walkthrough", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "agent-image-folded");
  const toast = page.locator(".toast", { hasText: "No image is visible in the agent pane." });
  await surface.locator("[data-agent-composer] textarea").focus();
  await runCommand(page, "View Agent Image");
  await expect(toast).toBeVisible();
  await toast.getByRole("button", { name: "Dismiss" }).click();
  await expect(toast).toHaveCount(0);

  await writeFile(join(sessionWorktrees(weavie.workspace)[0]!, "shot.png"), PNG);
  const walkthrough = {
    id: "thumbnail",
    title: "Thumbnail",
    problem: "Which image is visible?",
    gist: "![Walkthrough image](shot.png)",
    example: "A thumbnail",
    stops: [
      {
        id: "preview",
        name: "Preview",
        title: "Preview",
        lead: "Read the note.",
        code: [{ path: "notes.txt", from: 1, to: 1 }],
      },
    ],
  };
  await submitAcpDraft(surface, `block:claude:publishWalkthrough:${JSON.stringify(walkthrough)}`);
  const card = surface.locator('[data-agent-walkthrough="thumbnail"]');
  const image = card.getByAltText("Walkthrough image");
  await expect(image).toHaveJSProperty("naturalWidth", 2);
  await card.locator(".agent-card-toggle").click();
  await expect(card.locator("[inert] img")).toHaveCount(1);
  await surface.locator("[data-agent-composer] textarea").focus();
  await runCommand(page, "View Agent Image");
  await expect(toast).toBeVisible();
  await expect(page.getByRole("dialog", { name: "Zoomed embed" })).toHaveCount(0);
});

test("the agent receives success only when View Agent Image opens the viewer", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "agent-image-command-result");
  const command = 'mcp:runCommand:{"id":"weavie.agent.viewImage"}';
  const viewer = page.getByRole("dialog", { name: "Zoomed embed" });
  await submitAcpDraft(surface, command);
  await expect(surface.locator(".agent-entry-result").last()).toContainText(
    /runCommand failed:.*declined the request/,
  );
  await expect(viewer).toHaveCount(0);

  await writeFile(join(sessionWorktrees(weavie.workspace)[0]!, "shot.png"), PNG);
  await submitAcpDraft(surface, "![Diagram](shot.png)");
  await expect(surface.getByAltText("Diagram")).toHaveJSProperty("naturalWidth", 2);
  await submitAcpDraft(surface, command);
  await expect(viewer.locator("img")).toHaveAttribute("alt", "Diagram");
  await expect(surface.locator(".agent-entry-result").last()).toContainText(
    "runCommand: Ran weavie.agent.viewImage.",
  );
});

test("a linked image in the plan editor opens its authored destination", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "agent-plan-image-link");
  await writeFile(join(sessionWorktrees(weavie.workspace)[0]!, "shot.png"), PNG);
  await submitAcpDraft(surface, "plan-document:[![Diagram](shot.png)](notes.txt)");
  await surface.locator(".agent-entry-plan").getByRole("button", { name: "Open plan" }).click();
  const image = page
    .locator(".editor-plan")
    .getByRole("link", { name: "Diagram" })
    .getByRole("img");
  await expect(image).toHaveJSProperty("naturalWidth", 2);
  await image.click();
  await expect(page.locator(".editor-tab.active")).toContainText("notes.txt");
  await expect(page.getByRole("dialog", { name: "Zoomed embed" })).toHaveCount(0);
});

test("a remote image says why it didn't load when remote images are off", async ({ page }) => {
  const surface = await createAcpSession(page, "agent-remote-images");
  await submitAcpDraft(surface, 'mcp:setSetting:{"key":"agent.remoteImages","value":false}');
  await expect(surface.locator(".agent-entry-result")).toContainText("setSetting:");

  await submitAcpDraft(surface, "![web](https://example.com:8443/a.png)");

  await expect(surface.locator(".agent-image-status")).toHaveText(
    "Image unavailable: Remote images are off (setting agent.remoteImages).",
  );
  await expect(surface.locator(".agent-image img")).toHaveCount(0);

  // The refusal isn't kept past the reply that saw it: turning the setting on lets the next reply try again.
  await submitAcpDraft(surface, 'mcp:setSetting:{"key":"agent.remoteImages","value":true}');
  await expect(surface.locator(".agent-entry-result").last()).toContainText("setSetting:");
  // A port the address rule refuses before any request, so the retry is visible without network access.
  await submitAcpDraft(surface, "again ![web](https://example.com:8443/a.png)");
  await expect(
    surface.locator(".agent-markdown", { hasText: "echo: again" }).locator(".agent-image-status"),
  ).toHaveText(
    "Image unavailable: Only https images on the default port, without a user name, load.",
  );
});
