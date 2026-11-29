import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import { createAcpSession, submitAcpDraft } from "../harness/acp-session";
import { expectRevealed } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";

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

const startup = [
  "export async function start(host: Host): Promise<void> {",
  "  await host.restore();",
  "  host.markReady();",
  "}",
  "",
  "export async function restore(sessions: Session[]): Promise<void> {",
  "  for (const session of sessions) await session.load();",
  "}",
  "",
].join("\n");

const evidence = {
  id: "slow-start",
  title: "The window stays white until the slowest session restores.",
  path: {
    title: "How one session holds the page",
    frames: [
      { path: "startup.ts", line: 2, token: "restore", text: "Start waits for every restore." },
      {
        path: "startup.ts",
        line: 7,
        token: "session.load()",
        text: "Each session loads in turn.",
        flag: "waits here",
      },
    ],
  },
  chart: {
    kind: "bar",
    x: { type: "category" },
    series: [
      {
        name: "restore ms",
        points: [
          ["a", 120],
          ["b", 4800],
        ],
      },
    ],
  },
  table: {
    columns: [
      { name: "session", type: "text" },
      { name: "ms", type: "number" },
    ],
    rows: [
      ["a", 120],
      ["b", 4800],
    ],
  },
};

test("a finding opens to its call path, chart and table, and a frame's file opens at its line", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "finding-evidence");
  await writeFile(join(sessionWorktrees(weavie.workspace)[0]!, "startup.ts"), startup);
  const card = surface.locator(".agent-finding");
  const frames = card.locator(".agent-call-frame");
  const pin = (finding: object): string => `block:claude:pinFinding:${JSON.stringify(finding)}`;

  // A frame whose line does not hold its token is refused with the real line, and nothing is pinned.
  const wrong = structuredClone(evidence);
  wrong.path.frames[1]!.line = 6;
  await submitAcpDraft(surface, pin(wrong));
  await surface.locator("summary", { hasText: "1 other" }).click();
  await surface.locator("summary", { hasText: "show output" }).click();
  await expect(surface.getByText("'session.load()' is on line 7.")).toBeVisible();
  await expect(card).toHaveCount(0);

  await submitAcpDraft(surface, pin(evidence));
  await card.getByRole("button", { expanded: false }).first().click();

  // The flagged frame starts picked: its lines as the file holds them, its own line lit and its token marked.
  await expect(frames).toHaveCount(2);
  await expect(frames.nth(1)).toHaveAttribute("data-picked", "");
  await expect(frames.nth(1).locator(".agent-call-flag")).toHaveText("waits here");
  await expect(card.locator(".agent-call-line[data-at]")).toHaveText(
    /^7\s+for \(const session of sessions\) await session\.load\(\);/,
  );
  await expect(card.locator(".agent-call-line mark")).toHaveText("session.load()");
  await expect(card.locator(".agent-call-line")).toHaveCount(7);
  await expect(card.locator("canvas")).toBeVisible();
  await expect(card.locator(".agent-table-row")).toHaveCount(2);

  // Arrow keys step through the frames, and the picked frame's path opens the file at its line.
  await frames.nth(1).getByRole("button").press("ArrowUp");
  await expect(frames.nth(0)).toHaveAttribute("data-picked", "");
  await expect(frames.nth(0).getByRole("button")).toBeFocused();
  await expect(card.locator(".agent-call-line[data-at]")).toHaveText(
    /^2\s+await host\.restore\(\);/,
  );
  await card.getByRole("link", { name: "startup.ts:2" }).click();
  await expectRevealed(page, "startup.ts", 2);

  // A correction is another path: its own flagged frame is picked and its table is unsorted, whatever the user did to the one it replaced.
  await card.locator(".agent-table-sort").first().dblclick();
  await expect(card.locator(".agent-table-row").first()).toContainText("b");
  await submitAcpDraft(surface, pin(evidence));
  await expect(frames.nth(1)).toHaveAttribute("data-picked", "");
  await expect(card.locator(".agent-table-row").first()).toContainText("a");
});
