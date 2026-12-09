import { expect } from "@playwright/test";
import { CommandIds } from "../src/commands/types";
import { cardTabPath } from "../src/editor/tab-entry";
import { agentTurns, test } from "./harness/agent-pane";
import { mockCommand } from "./mock-host";

const side = {
  providerId: "acp",
  conversationId: "side",
  anchorTurnId: "h0",
  threadId: "side-thread",
  isPrimaryThread: false,
};

test("a side conversation spaces its turns like the pane and keeps its reply box clear of them", async ({
  openPanes,
}) => {
  const { body, host, page, session } = await openPanes({ "nested-spacing": agentTurns(1) });
  const compact = page.getByRole("button", { name: "Agent", exact: true });
  if (await compact.isVisible()) await compact.click();
  await expect(page.getByText("Answer 0", { exact: true })).toBeVisible();
  const turn = (turnId: string, prompt: string, reply: string): void => {
    host.publishAgentPane(session.address, { ...side, turnId, type: "turn-started" });
    host.publishAgentPane(session.address, {
      ...side,
      turnId,
      type: "user-message",
      itemId: `side-prompt-${turnId}`,
      text: prompt,
    });
    host.publishAgentPane(session.address, {
      ...side,
      turnId,
      type: "item-completed",
      itemId: `side-reply-${turnId}`,
      itemType: "agentMessage",
      status: "completed",
      text: reply,
    });
    host.publishAgentPane(session.address, {
      ...side,
      turnId,
      type: "turn-completed",
      status: "completed",
    });
  };
  host.publishAgentPane(session.address, {
    ...side,
    turnId: "1",
    type: "side-conversation-started",
    status: "forking",
    text: "First side question",
  });
  turn("1", "First side question", "First side answer");
  turn("2", "Second side question", "Second side answer");

  const aside = body.locator(".agent-aside");
  const entries = aside.locator(".agent-aside-transcript .agent-entry");
  await expect(entries).toHaveCount(4);
  const edges = await entries.evaluateAll((elements) =>
    elements.map((element) => {
      const { top, bottom } = element.getBoundingClientRect();
      return { top, bottom };
    }),
  );
  const gaps = edges.slice(1).map((edge, index) => Math.round(edge.top - edges[index]!.bottom));
  // A prompt keeps 9px above and 7px below it; a reply 5px above.
  expect(gaps).toEqual([12, 9, 12]);

  await aside.getByRole("button", { name: "Reply", exact: true }).click();
  const reply = aside.getByRole("textbox", { name: "Reply to BTW" });
  await expect(reply).toBeFocused();
  const clearance = await reply.evaluate(
    (element) =>
      element.getBoundingClientRect().top -
      element.closest("div:has(> .agent-aside-reply)")!.getBoundingClientRect().top,
  );
  expect(clearance).toBeGreaterThanOrEqual(6);
  // Focus shows on the border, so the card's clipped edge cuts nothing off.
  await expect(reply).toHaveCSS("outline-style", "none");

  // A press on the box's padding stays in the reply, and the box's corner drags it taller.
  const box = aside.locator(".ui-draft");
  await reply.blur();
  await box.click({ position: { x: 30, y: 3 } });
  await expect(reply).toBeFocused();
  const { x, y, width, height } = (await box.boundingBox())!;
  await page.mouse.move(x + width - 3, y + height - 3);
  await page.mouse.down();
  await page.mouse.move(x + width - 3, y + height + 57);
  await page.mouse.up();
  expect((await box.boundingBox())!.height).toBeGreaterThan(height + 40);
});

test("a closed BTW keeps an open finding comment and recovers a send refused after closure", async ({
  openPanes,
}) => {
  const { body, host, page, session } = await openPanes({ "closed-finding": agentTurns(1) });
  await expect(page.getByText("Answer 0", { exact: true })).toBeVisible();
  const bindings = [
    { command: CommandIds.sendAgentSelectionComment, key: "Enter" },
    { command: CommandIds.addAgentSelectionComment, key: "$mod+Enter" },
  ];
  host.publishHost("commands", "catalog", {
    commands: bindings.map(({ command, key }) =>
      mockCommand({
        id: command,
        title: command,
        keys: [key],
        runsIn: "web",
        owner: "client",
        executionLane: "weavie.session.input",
        scope: "session",
      }),
    ),
    keybindings: bindings.map((binding) => ({ ...binding, when: "agentSelectionCommentFocused" })),
  });
  const id = "cause";
  const turn = { ...side, turnId: "1" };
  const row = { ...turn, type: "item-completed", blockId: id };
  host.publishAgentPaneBatch(session.address, [
    { ...turn, type: "side-conversation-started", status: "ready", text: "Side question" },
    { ...turn, type: "turn-started" },
    { ...row, itemType: "block", itemId: "pin", category: "finding" },
    { ...row, itemType: "findingUpdate", itemId: "correction", text: "Another caller" },
  ]);
  host.publishSession(session.address, "agent", "block", {
    providerId: side.providerId,
    conversationId: side.conversationId,
    generation: 1,
    revision: 1,
    block: {
      id,
      title: "Two callers",
      finding: {
        table: {
          replacementCount: 0,
          firstRowId: 0,
          columns: [{ name: "Caller", type: "text" }],
          rows: [["Lookup"]],
        },
      },
    },
  });

  const aside = body.locator("[data-agent-aside]");
  // Pinned again in its own turn, the finding changes in place: one card.
  const update = aside.locator(".agent-finding");
  await expect(update).toHaveCount(1);
  const comment = update.getByRole("button", { name: "Comment on Finding" });
  const dialog = page.getByRole("dialog", { name: "Comment on Finding" });
  const draft = dialog.getByRole("textbox");
  const send = dialog.getByRole("button", { name: "Send", exact: true });
  await expect(aside.getByRole("button", { name: "Stop", exact: true })).toBeVisible();
  await expect(comment).toBeEnabled();
  await comment.click();
  await draft.fill("First question");
  await draft.press("Enter");
  const sent = await host.waitForSession(session.address, "event", "agent", "replyAside");
  const { submission } = sent.payload as { submission: { id: string } };

  await comment.click();
  await draft.fill("Second question");
  await expect(send).toBeEnabled();
  host.publishAgentPane(session.address, {
    ...turn,
    type: "side-conversation-closed",
    status: "closed",
  });
  await expect(comment).toBeDisabled();
  await expect(dialog.getByRole("status")).toContainText("This BTW is closed");
  await expect(send).toBeDisabled();
  await expect(dialog.getByRole("button", { name: "Add to context" })).toBeDisabled();
  await draft.press("ControlOrMeta+Enter");
  await draft.press("Enter");
  await expect(draft).toHaveValue("Second question");

  host.publishSession(session.address, "agent", "submissionState", {
    id: submission.id,
    attachmentIds: [],
    status: "rejected",
    error: "The side conversation has ended.",
  });
  await expect(aside.getByRole("status")).toHaveText("The side conversation has ended.");
  const recovered = 'Finding "Two callers" (cause)\n\nComment:\nFirst question';
  const unsent = aside.getByRole("textbox", { name: "Unsent BTW text" });
  await expect(unsent).toHaveValue(recovered);
  await expect(draft).toHaveValue("Second question");
  await draft.press("Escape");
  await update.locator(".agent-table-cell").click();
  await expect(unsent).toHaveValue(recovered);
  await expect(aside.getByRole("button", { name: "Reply", exact: true })).toHaveCount(0);
  host.publishSession(session.address, "editor", "openOverlay", {
    path: cardTabPath({ kind: "aside", conversationId: side.conversationId }),
    kind: "aside",
    intent: "navigation",
  });
  const tab = page.locator(".editor-agent-view");
  await expect(tab.getByRole("textbox", { name: "Unsent BTW text" })).toHaveValue(recovered);
  await expect(
    tab.locator(".agent-finding").getByRole("button", { name: "Comment on Finding" }),
  ).toBeDisabled();
  expect(
    host.received.filter(
      (message) => message.feature === "agent" && ["replyAside", "submit"].includes(message.name),
    ),
  ).toEqual([sent]);
});

test("a BTW collapses and expands at a press, before the host records it, and follows the host once it agrees", async ({
  openPanes,
}) => {
  const { body, host, session } = await openPanes({ "btw-collapse": agentTurns(1) });
  host.publishAgentPane(session.address, {
    ...side,
    turnId: "1",
    type: "side-conversation-started",
    status: "forking",
    text: "Side question",
  });
  const aside = body.locator(".agent-aside");
  const collapse = aside.getByRole("button", { name: "Collapse BTW", exact: true });
  const expand = aside.getByRole("button", { name: "Expand BTW", exact: true });
  const recorded = (status: "collapsed" | "expanded"): void =>
    host.publishAgentPane(session.address, {
      ...side,
      turnId: "1",
      type: "side-conversation-collapsed",
      status,
    });
  const sent = () => host.received.filter((message) => message.name === "setCardCollapsed").length;

  // The host never answers these presses until told to, so the card moves on the press alone.
  await collapse.click();
  await expect(expand).toBeVisible();
  await expand.click();
  await expect(collapse).toBeVisible();
  expect(sent()).toBe(2);
  // The echo of the first press, and a reply after it, don't fold the card the second press opened.
  recorded("collapsed");
  host.publishAgentPane(session.address, {
    ...side,
    turnId: "1",
    type: "item-completed",
    itemId: "after-echo",
    itemType: "agentMessage",
    status: "completed",
    text: "Reply after the first echo",
  });
  await expect(aside.getByText("Reply after the first echo")).toBeVisible();
  await expect(collapse).toBeVisible();
  // Once the host has recorded both presses, a change it records elsewhere shows.
  recorded("expanded");
  recorded("collapsed");
  await expect(expand).toBeVisible();
});
