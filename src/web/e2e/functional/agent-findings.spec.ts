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

test("a finding's id in a reply shows what it found on hover and opens its card on click", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "agent-finding-mention");
  const card = surface.locator(".agent-finding");
  await submitAcpDraft(surface, pin("The review opens with no merge check.", "One caller."));
  await expect(card.locator(".agent-finding-title")).toBeVisible();

  await submitAcpDraft(surface, "see *cause* and *other*");

  const mention = surface.locator(".agent-markdown .agent-finding-ref");
  await expect(mention).toHaveText(["cause"]);
  await mention.hover();
  await expect(mention).toHaveAttribute("title", "The review opens with no merge check.");
  await mention.click();
  await expect(card.locator(".agent-finding-detail")).toHaveText("One caller.");
  await expect(card).toBeInViewport();
});
