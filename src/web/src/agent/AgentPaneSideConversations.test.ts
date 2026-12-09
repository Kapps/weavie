import { describe, expect, it } from "vitest";
import type { AgentPaneUpdate } from "../bridge";
import { toAgentSubagents, toAgentTranscript } from "./AgentPaneTestModel";

const primary = {
  providerId: "acp",
  threadId: "primary",
  turnId: "1",
} as const;

function answer(itemId: string, text: string): AgentPaneUpdate {
  return { ...primary, type: "item-completed", itemType: "agentMessage", itemId, text };
}

function aside(conversationId: string): AgentPaneUpdate {
  return {
    providerId: "acp",
    type: "side-conversation-started",
    conversationId,
    anchorTurnId: "1",
    text: conversationId,
  };
}

function order(messages: readonly AgentPaneUpdate[]): string[] {
  return toAgentTranscript(messages).map((entry) => entry.conversationId ?? entry.text ?? entry.id);
}

describe("side conversation placement", () => {
  it("keeps a BTW at its creation position as the same primary turn continues", () => {
    const initial: AgentPaneUpdate[] = [
      { ...primary, type: "user-message", text: "Main question" },
      answer("before", "Before the aside"),
      aside("btw"),
    ];

    expect(order(initial)).toEqual(["Main question", "Before the aside", "btw"]);
    expect(order([...initial, answer("after", "After the aside")])).toEqual([
      "Main question",
      "Before the aside",
      "btw",
      "After the aside",
    ]);
  });

  it("keeps creation order through streaming completion, overlapping asides, and replies", () => {
    const messages: AgentPaneUpdate[] = [
      { ...primary, type: "user-message", text: "Main question" },
      { ...answer("stream", ""), type: "item-started" },
      aside("first aside"),
      { ...answer("stream", "Before the aside"), type: "agent-message-delta" },
      answer("after", "Between the asides"),
      aside("second aside"),
      answer("stream", "Before the aside"),
      answer("tail", "After both asides"),
      {
        ...answer("reply", "Side follow-up"),
        threadId: "first-child",
        conversationId: "first aside",
        anchorTurnId: "1",
      },
    ];

    expect(order(messages)).toEqual([
      "Main question",
      "Before the aside",
      "first aside",
      "Between the asides",
      "second aside",
      "After both asides",
    ]);
    expect(toAgentTranscript(messages)[2]?.asideEntries?.map((entry) => entry.text)).toEqual([
      "first aside",
      "Side follow-up",
    ]);
  });
});

function subagent(conversationId: string, parent: string | null): AgentPaneUpdate[] {
  const nested = { providerId: "acp", conversationId, anchorTurnId: "1", threadId: conversationId };
  return [
    {
      ...nested,
      type: "subagent-started",
      summary: `name ${conversationId}`,
      text: `task ${conversationId}`,
      parentItemId: parent,
      startedAtMs: 1_000,
      status: "running",
    },
    { ...nested, type: "turn-started", turnId: "1", isPrimaryThread: false },
    { ...nested, type: "item-started", turnId: "1", itemId: "tool:a", itemType: "tool" },
  ];
}

describe("walkthrough requests", () => {
  it.each([
    "turn-completed",
    "side-conversation-closed",
  ])("preserves a stopped %s through provider cleanup", (type) => {
    const card = {
      ...aside("guide"),
      category: "walkthrough",
      summary: "Ledger",
      status: "opening",
    };
    const history = [
      card,
      { ...card, type, status: "cancelled" },
      { ...card, type: "side-conversation-closed", status: "closed" },
    ];
    expect(toAgentTranscript(history)[0]).toMatchObject({
      asideActive: false,
      asideReplyable: false,
      walkthroughRequest: { stopped: true },
    });
    expect(toAgentTranscript([...history, card])[0]).toMatchObject({
      asideActive: true,
      walkthroughRequest: { stopped: false },
    });
  });

  it("keeps one request through a failed opening and retry, preserving the backing conversation", () => {
    const start = {
      ...aside("guide"),
      category: "walkthrough",
      summary: "Ledger",
      status: "opening",
      text: "Generated ask",
    };
    const failure = { ...start, type: "side-conversation-failed", status: "failed" };
    const error = { ...start, type: "error", text: "Provider refused to open" };
    const history = [start, error, failure];
    expect(toAgentTranscript(history)[0]).toMatchObject({
      label: "Ledger",
      summary: "Generated ask",
      walkthroughRequest: { error: error.text },
      asideActive: false,
    });
    const retried = toAgentTranscript([...history, start, aside("btw")]);
    expect(retried).toHaveLength(2);
    expect(retried[0]).toMatchObject({
      conversationId: "guide",
      walkthroughRequest: { error: null, stopped: false },
      asideActive: true,
    });
    expect(retried[1]?.walkthroughRequest).toBeUndefined();
  });
});

describe("side conversation collapse", () => {
  it("follows the latest recorded collapse and never renders it as a nested entry", () => {
    const toggle = (status: string): AgentPaneUpdate => ({
      ...aside("btw"),
      type: "side-conversation-collapsed",
      status,
    });
    const entry = (messages: AgentPaneUpdate[]) =>
      toAgentTranscript([aside("btw"), ...messages]).find((item) => item.kind === "aside")!;

    expect(entry([]).asideCollapsed).toBe(false);
    expect(entry([toggle("collapsed")]).asideCollapsed).toBe(true);
    expect(entry([toggle("collapsed"), toggle("expanded")]).asideCollapsed).toBe(false);
    expect(entry([toggle("collapsed")]).asideEntries).toEqual(entry([]).asideEntries);
  });
});

describe("subagent cards", () => {
  it("keeps subagents outside the transcript, naming a nested spawn's parent", () => {
    const outer = subagent("outer", null);
    const inner = subagent("inner", "outer");
    const messages = [
      { ...primary, type: "user-message", text: "Main question" },
      ...outer,
      ...inner,
      answer("after", "After the spawn"),
    ];
    const entries = toAgentSubagents(messages);
    expect(toAgentTranscript(messages).map((entry) => entry.kind)).toEqual(["message", "message"]);

    expect(entries.map((entry) => entry.kind)).toEqual(["subagent", "subagent"]);
    expect(entries[0]!.subagent).toEqual({
      completedAtMs: null,
      name: "name outer",
      startedAtMs: 1_000,
      state: "running",
      task: "task outer",
      via: null,
    });
    expect(entries[1]!.subagent?.via).toBe("name outer");
    expect(entries[0]!.streaming).toBe(true);
  });

  it("takes its final state and completion time from the subagent's turn completion", () => {
    const [entry] = toAgentSubagents([
      ...subagent("child", null),
      {
        providerId: "acp",
        conversationId: "child",
        anchorTurnId: "1",
        threadId: "child",
        turnId: "1",
        type: "turn-completed",
        status: "failed",
        completedAtMs: 9_000,
      },
    ]);

    expect(entry!.subagent).toMatchObject({ state: "failed", completedAtMs: 9_000 });
    expect(entry!.tone).toBe("error");
    expect(entry!.streaming).toBe(false);
  });
});

describe("subagents owned by a BTW", () => {
  it("keeps the BTW turn active when its child finishes", () => {
    const messages: AgentPaneUpdate[] = [
      aside("btw"),
      { ...primary, type: "turn-started", conversationId: "btw" },
      subagent("child", "btw")[0]!,
      { type: "turn-completed", providerId: "acp", conversationId: "child", status: "completed" },
    ];
    expect(toAgentTranscript(messages)[0]!.asideActive).toBe(true);
    messages.push({
      ...primary,
      type: "turn-completed",
      conversationId: "btw",
      status: "end_turn",
    });
    expect(toAgentTranscript(messages)[0]!.asideActive).toBe(false);
  });

  it("retains BTW children and descendants in the roster in receive order", () => {
    const messages: AgentPaneUpdate[] = [
      answer("main", "Main answer"),
      aside("first"),
      { ...primary, type: "turn-started", conversationId: "first" },
      ...subagent("child", "first"),
      aside("second"),
      ...subagent("other", "second"),
      ...subagent("descendant", "child"),
      { ...answer("result", "Child result"), conversationId: "child", threadId: "child" },
      { type: "turn-completed", providerId: "acp", conversationId: "child", status: "completed" },
      ...subagent("main-child", null),
      answer("later", "Main continues"),
    ];
    const entries = toAgentTranscript(messages);
    expect(entries.map((entry) => entry.conversationId ?? entry.text)).toEqual([
      "Main answer",
      "first",
      "second",
      "Main continues",
    ]);
    const first = entries[1]!;
    expect(first.kind).toBe("aside");
    expect(first.asideActive).toBe(true);
    expect(first.asideEntries?.map((entry) => entry.text)).toEqual(["first"]);
    const agents = toAgentSubagents(messages);
    expect(agents.map((entry) => entry.conversationId)).toEqual([
      "child",
      "descendant",
      "other",
      "main-child",
    ]);
    const child = agents[0]!;
    expect(child.subagent?.state).toBe("completed");
    expect(child.asideEntries?.some((entry) => entry.text === "Child result")).toBe(true);
    expect(agents[1]!.subagent?.via).toBe("name child");
    expect(entries[2]!.asideEntries?.map((entry) => entry.text)).toEqual(["second"]);
  });
});

it("keeps a completed workflow thread named and read-only on replay", () => {
  const marker = { ...aside("stage"), summary: "Review" };
  const entry = toAgentTranscript([
    marker,
    { ...marker, type: "turn-started", turnId: "1" },
    { ...marker, type: "turn-completed", turnId: "1", status: "completed" },
    { ...marker, type: "side-conversation-closed", status: "closed" },
  ]).find((item) => item.kind === "aside")!;
  expect(entry.label).toBe("Review");
  expect(entry.asideActive).toBe(false);
  expect(entry.asideReplyable).toBe(false);
  expect(entry.tone).toBe("assistant");
});
