import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { expect, test } from "../harness/fixtures";

const pin = (title: string, detail?: string): string =>
  `block:claude:pinFinding:${JSON.stringify({ id: "cause", title, ...(detail ? { detail } : {}) })}`;

test("a pinned finding is a card where it was pinned, opens to its detail, and is replaced in place", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "agent-findings");
  const card = surface.locator(".agent-finding");

  await submitAcpDraft(
    surface,
    pin("The review opens with no merge check.", "`ReadOperationAsync` has **one** caller."),
  );

  await expect(card.locator(".agent-finding-title")).toHaveText(
    "The review opens with no merge check.",
  );
  // The pin is never drawn as a tool call.
  await expect(
    surface.locator(".agent-entry:not(.agent-tone-user)").getByText("pinFinding"),
  ).toHaveCount(0);
  await expect(card.locator(".agent-finding-detail")).toHaveCount(0);
  await card.getByRole("button", { expanded: false }).click();
  await expect(card.locator(".agent-finding-detail strong")).toHaveText("one");

  await submitAcpDraft(surface, pin("The review checks for a merge, but too late."));

  await expect(card).toHaveCount(1);
  await expect(card.locator(".agent-finding-title")).toHaveText(
    "The review checks for a merge, but too late.",
  );
  // The replacement carries no detail, so the card has nothing to open.
  await expect(card.getByRole("button")).toHaveCount(0);
  await expect(card).not.toHaveAttribute("data-open");

  await page.reload();
  await expect(page.locator('[data-surface="structured-agent"] .agent-finding-title')).toHaveText(
    "The review checks for a merge, but too late.",
  );
});

test("a finding's id in a reply says what it found and shows its card, and only the primary conversation's", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "agent-finding-mention");
  const card = surface.locator(".agent-finding");
  await submitAcpDraft(surface, pin("The review opens with no merge check.", "One caller."));
  await expect(card.locator(".agent-finding-title")).toBeVisible();

  // A long reply pushes the card out of view; an authored link in emphasis keeps its destination.
  await submitAcpDraft(
    surface,
    `${"filler ".repeat(900)} see *cause*, *other* and *[cause](https://example.com)*`,
  );
  const mention = surface.locator(".agent-markdown .agent-finding-ref");
  await expect(mention).toHaveText(["cause"]);
  await expect(surface.locator('.agent-markdown a[href="https://example.com"]')).toHaveText(
    "cause",
  );
  await expect(card).not.toBeInViewport();

  await mention.focus();
  await expect(mention).toHaveAttribute("title", "The review opens with no merge check.");
  await page.keyboard.press("Enter");
  await expect(card.locator(".agent-finding-detail")).toHaveText("One caller.");
  await expect(card).toBeInViewport();

  // Shown once: the reader can leave it again.
  await surface.locator(".agent-transcript").hover();
  await page.mouse.wheel(0, 100_000);
  await expect(card).not.toBeInViewport();
  await submitAcpDraft(surface, "next");
  await expect(surface).toContainText("echo: next");
  await expect(card).not.toBeInViewport();

  // A side conversation's reply names no finding of the primary's.
  await submitAcpDraft(surface, "/btw about *cause*");
  const aside = surface.locator("[data-agent-aside]");
  await expect(aside).toContainText("echo: about cause");
  await expect(aside.locator(".agent-finding-ref")).toHaveCount(0);
});
