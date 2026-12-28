import { expect } from "@playwright/test";
import { CommandIds } from "../src/commands/types";
import {
  type AgentPane,
  agentTurns,
  anchorMovement,
  type OpenPanes,
  publishDelta,
  readAnchor,
  test,
  untilStill,
  wheelUp,
} from "./harness/agent-pane";
import { frames } from "./harness/render-budget";
import { mockCommand } from "./mock-host";

// Another pane can hide the agent pane, in fullscreen or not; showing it again returns the reader where they left it.

// Opens one session per name, each with `turns` turns; the pane shows the first.
async function openPane(openPanes: OpenPanes, turns: number, names: string[]): Promise<AgentPane> {
  const pane = await openPanes(Object.fromEntries(names.map((name) => [name, agentTurns(turns)])));
  const command = (id: string) =>
    mockCommand({
      id,
      title: id,
      runsIn: "web",
      owner: "client",
      executionLane: "weavie.view",
      scope: "global",
      keys: [],
    });
  pane.host.publishHost("commands", "catalog", {
    commands: [command(CommandIds.focusPaneByIndex), command(CommandIds.showAgentFinding)],
    keybindings: [
      ...[1, 2].map((index) => ({
        key: `ctrl+${index}`,
        command: CommandIds.focusPaneByIndex,
        args: { index },
      })),
      { key: "ctrl+shift+9", command: CommandIds.showAgentFinding, args: { id: "found" } },
    ],
  });
  await expect(pane.page.getByText(`Answer ${turns - 1}`, { exact: true })).toBeVisible();
  return pane;
}

const height = (pane: AgentPane): Promise<number> =>
  pane.body.evaluate((element) => element.clientHeight);

// Reads 2,500px up in a fullscreen agent pane, then shows the second pane in its place.
async function readThenLeave(
  pane: AgentPane,
): Promise<{ id: string; top: number; height: number }> {
  await pane.page.locator(".agent-surface .pane-fullscreen").click();
  await wheelUp(pane, 2500, 2400);
  const anchor = { ...(await pane.body.evaluate(readAnchor)), height: await height(pane) };
  await pane.page.keyboard.press("Control+2");
  await expect(pane.body).toBeHidden();
  return anchor;
}

async function comeBack(pane: AgentPane): Promise<void> {
  await pane.page.keyboard.press("Control+1");
  await expect(pane.body).toBeVisible();
  await pane.body.evaluate(untilStill);
}

async function showSession(pane: AgentPane, name: string): Promise<void> {
  await pane.page.locator(`.session-chip[title^="${name} —"]`).click();
  await expect(pane.page.locator(".session-chip.active")).toHaveAttribute(
    "title",
    new RegExp(`^${name} —`),
  );
}

// One turn into the first session, its reply streamed as `deltas` small deltas.
async function streamTurn(pane: AgentPane, deltas: number): Promise<void> {
  const live = { providerId: "acp", turnId: "live" };
  pane.host.publishAgentPane(pane.session.address, {
    ...live,
    type: "user-message",
    itemId: "u-live",
    text: "Prompt live",
  });
  pane.host.publishAgentPane(pane.session.address, { ...live, type: "turn-started" });
  for (let step = 0; step < deltas; step++) {
    publishDelta(pane, "a-live");
    await frames(pane.page, 1);
  }
  pane.host.publishAgentPane(pane.session.address, {
    ...live,
    type: "turn-completed",
    status: "completed",
  });
}

test("output that streams while the pane is hidden keeps the reader's row", async ({
  openPanes,
}) => {
  const pane = await openPane(openPanes, 30, ["hidden-stream"]);
  const anchor = await readThenLeave(pane);
  await streamTurn(pane, 60);
  await comeBack(pane);
  expect(Math.abs(await pane.body.evaluate(anchorMovement, anchor))).toBeLessThanOrEqual(1);
});

test("a pane shown taller after output keeps the reader's bottom edge", async ({ openPanes }) => {
  const pane = await openPane(openPanes, 30, ["hidden-resize"]);
  const anchor = await readThenLeave(pane);
  await streamTurn(pane, 60);
  const { width, height: pageHeight } = pane.page.viewportSize()!;
  await pane.page.setViewportSize({ width, height: pageHeight + 200 });
  await comeBack(pane);
  const grown = (await height(pane)) - anchor.height;
  expect(grown).toBeGreaterThan(0);
  const moved = await pane.body.evaluate(anchorMovement, anchor);
  expect(Math.abs(moved - grown)).toBeLessThanOrEqual(1);
});

test("output that arrives while another session is shown keeps the reader's row", async ({
  openPanes,
}) => {
  const pane = await openPane(openPanes, 30, ["away", "other"]);
  await wheelUp(pane, 2500, 2400);
  const anchor = await pane.body.evaluate(readAnchor);
  await showSession(pane, "other");
  await streamTurn(pane, 60);
  await showSession(pane, "away");
  await pane.body.evaluate(untilStill);
  expect(Math.abs(await pane.body.evaluate(anchorMovement, anchor))).toBeLessThanOrEqual(1);
});

for (const output of [false, true]) {
  test(`a pane remounted while hidden${output ? " after output" : ""} shows the reader's row and wheels from it`, async ({
    openPanes,
  }) => {
    const pane = await openPane(openPanes, 30, ["remounted", "other"]);
    const anchor = await readThenLeave(pane);
    if (output) await streamTurn(pane, 60);
    await showSession(pane, "other");
    await showSession(pane, "remounted");
    await comeBack(pane);
    expect(Math.abs(await pane.body.evaluate(anchorMovement, anchor))).toBeLessThanOrEqual(1);
    const before = await pane.body.evaluate((element) => -element.scrollTop);
    await pane.body.hover();
    await pane.page.mouse.wheel(0, -120);
    await expect
      .poll(() => pane.body.evaluate((element) => -element.scrollTop))
      .toBeGreaterThan(before);
    await pane.body.evaluate(untilStill);
    const after = await pane.body.evaluate((element) => -element.scrollTop);
    expect(after - before).toBeCloseTo(120, 0);
  });
}

test("a short reply that streams while the pane is hidden keeps it following", async ({
  openPanes,
}) => {
  const pane = await openPane(openPanes, 30, ["hidden-follow"]);
  await pane.page.locator(".agent-surface .pane-fullscreen").click();
  await pane.page.keyboard.press("Control+2");
  await expect(pane.body).toBeHidden();
  // Shorter than the start line, so it never pins.
  await streamTurn(pane, 36);
  await comeBack(pane);
  const next = { providerId: "acp", turnId: "next" };
  pane.host.publishAgentPaneBatch(pane.session.address, [
    { ...next, type: "user-message", itemId: "u-next", text: "Prompt next" },
    { ...next, type: "turn-started" },
    {
      ...next,
      type: "item-completed",
      itemId: "a-next",
      itemType: "agentMessage",
      status: "completed",
      text: "Next answer",
    },
    { ...next, type: "turn-completed", status: "completed" },
  ]);
  await expect(pane.body.getByText("Next answer", { exact: true })).toBeInViewport();
  await expect
    .poll(() => pane.body.evaluate((element) => -element.scrollTop))
    .toBeLessThanOrEqual(1);
});

test("Show Finding reveals a finding pinned while the pane is hidden", async ({ openPanes }) => {
  const pane = await openPane(openPanes, 30, ["hidden-finding"]);
  await readThenLeave(pane);
  const live = { providerId: "acp", turnId: "live" };
  pane.host.publishAgentPane(pane.session.address, {
    ...live,
    type: "user-message",
    itemId: "u-live",
    text: "Prompt live",
  });
  pane.host.publishAgentPane(pane.session.address, { ...live, type: "turn-started" });
  pane.host.publishSession(pane.session.address, "agent", "block", {
    providerId: "acp",
    generation: 1,
    revision: 1,
    block: { id: "found", title: "found", finding: {} },
  });
  pane.host.publishAgentPane(pane.session.address, {
    ...live,
    type: "item-completed",
    itemId: "found",
    itemType: "block",
    category: "finding",
    blockId: "found",
  });
  await expect(pane.page.locator(".agent-surface .finding-count")).toHaveText("1");
  await pane.page.keyboard.press("Control+Shift+9");
  await expect(pane.body.locator(".agent-finding")).toBeInViewport();
});

test("returning to the pane focuses its composer over an open reply box", async ({ openPanes }) => {
  const pane = await openPane(openPanes, 1, ["return-focus"]);
  const side = {
    providerId: "acp",
    conversationId: "side",
    anchorTurnId: "h0",
    threadId: "side-thread",
    isPrimaryThread: false,
    turnId: "1",
  };
  pane.host.publishAgentPaneBatch(pane.session.address, [
    { ...side, type: "side-conversation-started", status: "ready", text: "Side question" },
    { ...side, type: "turn-started" },
    { ...side, type: "user-message", itemId: "side-prompt", text: "Side question" },
    {
      ...side,
      type: "item-completed",
      itemId: "side-reply",
      itemType: "agentMessage",
      status: "completed",
      text: "Side answer",
    },
    { ...side, type: "turn-completed", status: "completed" },
  ]);
  const aside = pane.body.locator(".agent-aside");
  await aside.getByRole("button", { name: "Reply", exact: true }).click();
  await expect(aside.getByRole("textbox", { name: "Reply to BTW" })).toBeFocused();
  await pane.page.keyboard.press("Control+2");
  await expect(aside.getByRole("textbox", { name: "Reply to BTW" })).not.toBeFocused();
  await pane.page.keyboard.press("Control+1");
  await expect(pane.page.locator("[data-agent-composer] textarea")).toBeFocused();
});
