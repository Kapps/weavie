import { createRoot, createSignal } from "solid-js";
import { expect, it, vi } from "vitest";
import type { AgentPaneUpdate, ClientSession } from "../bridge";
import { AgentPaneAccumulator } from "./AgentPaneAccumulator";
import * as projection from "./AgentPaneMessages";
import { createAgentPaneModel } from "./AgentPaneModel";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { emptyTranscript } from "./AgentTranscriptSnapshot";
import { type ProgressDisplay, presentUpdates } from "./AgentUpdatePresentation";

vi.mock("solid-js", async () => await vi.importActual("solid-js/dist/solid.js"));
vi.mock("../bridge", () => ({ registerSessionFeature: () => () => {} }));

const base = { providerId: "acp", threadId: "main", turnId: "turn" };
const reply = (id: string, text: string): AgentPaneUpdate => ({
  ...base,
  type: "item-completed",
  itemType: "agentMessage",
  itemId: id,
  text,
});
const tool = (id: string, status: string): AgentPaneUpdate => ({
  ...base,
  type: "item-completed",
  itemType: "tool",
  itemId: id,
  category: "execute",
  status,
  text: `output of ${id}`,
  summary: id,
});
const final = (id: string, text: string): AgentPaneUpdate => ({ ...reply(id, text), final: true });
const thought = (id: string, text: string): AgentPaneUpdate => ({
  ...base,
  type: "item-completed",
  itemType: "thought",
  itemId: id,
  text,
});
const prompt: AgentPaneUpdate[] = [
  { ...base, type: "user-message", text: "Build this" },
  { ...base, type: "turn-started" },
];
function fixture() {
  const [display, setDisplay] = createSignal<ProgressDisplay>("folded");
  const model = createAgentPaneModel(
    {} as ClientSession,
    () => "collapsed",
    display,
    () => true,
  );
  let flush = () => {};
  const accumulator = new AgentPaneAccumulator((callback) => {
    flush = callback;
  });
  const send = (...messages: AgentPaneUpdate[]) => {
    accumulator.ingestBatch("pane", messages, model.publish);
    flush();
  };
  const entries = () => model.transcript().entries;
  /** Each row after the prompt: a reply's or thought's text, the work line's label, else its kind. */
  const rows = () =>
    entries()
      .filter((entry) => entry.tone !== "user" || entry.steer === true)
      .map((entry) =>
        entry.kind === "updates" ? `${entry.label} · ${entry.summary}` : (entry.text ?? entry.kind),
      );
  const line = () => entries().find((entry) => entry.kind === "updates")!;
  return { model, send, entries, rows, line, setDisplay };
}

it("folds a turn's thoughts, tools and narration into one line above the reply that followed them", () =>
  createRoot((dispose) => {
    const { model, send, entries, rows, line, setDisplay } = fixture();
    send(
      ...prompt,
      reply("first", "Inspecting"),
      thought("why", "**Reading the build**"),
      tool("read", "completed"),
      reply("second", "Building"),
      tool("build", "inProgress"),
    );
    expect(rows()).toEqual(["Working · 2 steps · 1 thought · 2 updates"]);
    expect(line().text).toBe("running execute: build");
    send(tool("build", "completed"), final("done", "Built"));
    send({ ...base, type: "turn-completed", status: "completed" });
    expect(rows()).toEqual(["Worked · 2 steps · 1 thought · 2 updates", "Built"]);
    expect(line().text).toBeNull();
    const result = model.transcript();
    expect(result.sectionLabels.get(result.entries[result.latestResultIndex!]!.id)).toBe("Results");

    const id = line().id;
    model.setActivityExpanded(id, true);
    expect(entries().map((entry) => entry.kind)).toEqual([
      "message",
      "updates",
      "message",
      "thought",
      "activity",
      "message",
      "activity",
      "message",
    ]);
    model.setActivityExpanded(id, false);
    setDisplay("all");
    expect(entries().some((entry) => entry.kind === "updates")).toBe(false);
    expect(entries().filter((entry) => entry.tone === "assistant")).toHaveLength(3);
    setDisplay("folded");
    expect(line().id).toBe(id);
    dispose();
  }));

it("puts the line under what the turn showed after its work, above the reply that follows", () =>
  createRoot((dispose) => {
    const { model, send, rows } = fixture();
    const warning = { ...base, type: "warning", itemId: "warn", summary: "Slow disk" };
    send(...prompt, tool("read", "completed"), warning);
    expect(rows()).toEqual(["notice", "Working · 1 step"]);
    send(final("done", "Built"));
    expect(rows()).toEqual(["notice", "Working · 1 step", "Built"]);
    expect(model.turns.transcript().entries.map((entry) => entry.kind)).toEqual([
      "message",
      "notice",
      "turn-work",
      "message",
    ]);
    dispose();
  }));

it("shows the reply being written until work follows it", () =>
  createRoot((dispose) => {
    const { send, rows } = fixture();
    send(...prompt, tool("read", "completed"), reply("note", "Reading the settings"));
    expect(rows()).toEqual(["Working · 1 step", "Reading the settings"]);
    send(tool("check", "completed"));
    expect(rows()).toEqual(["Working · 2 steps · 1 update"]);
    dispose();
  }));

it("keeps every reply the agent stopped on, with the line where the last work was", () =>
  createRoot((dispose) => {
    const { send, rows, line } = fixture();
    send(...prompt, reply("note", "Reading"), tool("read", "completed"), final("ask", "I need X"));
    expect(rows()).toEqual(["Working · 1 step · 1 update", "I need X"]);
    const id = line().id;
    // The agent stopped after the tool, so the message before it is marked late.
    send(tool("push", "completed"), reply("publish", "Publishing"));
    send(final("publish", "Publishing"), final("done", "Published"));
    send({ ...base, type: "turn-completed", status: "end_turn" });
    // A wake-up after the turn carries its turn id and joins its line.
    send(tool("late", "completed"), final("late-reply", "The late job finished"));
    expect(rows()).toEqual([
      "I need X",
      "Publishing",
      "Published",
      "Worked · 3 steps · 1 update",
      "The late job finished",
    ]);
    expect(line().id).toBe(id);
    dispose();
  }));

it("keeps the first thought, acknowledgement and later answer visible after a steer", () =>
  createRoot((dispose) => {
    const { send, entries, rows } = fixture();
    send(
      ...prompt,
      thought("early", "Planning"),
      tool("read", "completed"),
      { ...base, type: "user-steer", itemId: "steer", text: "Who is building?" },
      thought("answer", "I am"),
      thought("next", "Carrying on"),
      tool("build", "completed"),
      reply("ack", "Checking who is building"),
      tool("check", "completed"),
      reply("later", "The release worker is building"),
      tool("lint", "completed"),
    );
    expect(rows()).toEqual([
      "Who is building?",
      "I am",
      "Checking who is building",
      "The release worker is building",
      "Working · 4 steps · 2 thoughts",
    ]);
    expect(entries().find((entry) => entry.text === "I am")!.thoughtCollapsed).toBeUndefined();
    dispose();
  }));

it("treats an image sent with a steer as part of the steer", () =>
  createRoot((dispose) => {
    const { send, rows } = fixture();
    send(
      ...prompt,
      tool("read", "completed"),
      { ...base, type: "user-steer", itemId: "steer", text: "Use this" },
      { ...base, type: "user-image", itemId: "shot", status: "submitted", mediaType: "image/png" },
      tool("look", "completed"),
      thought("answer", "Using it"),
      reply("ack", "Switching to the screenshot"),
      tool("build", "completed"),
      final("done", "Built"),
    );
    expect(rows()).toEqual([
      "Use this",
      "message",
      "Using it",
      "Switching to the screenshot",
      "Working · 3 steps",
      "Built",
    ]);
    dispose();
  }));

it("reads a steer sent before the turn showed anything as a steer", () =>
  createRoot((dispose) => {
    const { send, rows } = fixture();
    send(
      ...prompt,
      { ...base, type: "user-steer", itemId: "steer", text: "Also lint" },
      thought("answer", "Adding lint"),
      reply("ack", "Linting too"),
      tool("lint", "completed"),
      final("done", "Built"),
    );
    expect(rows()).toEqual([
      "Also lint",
      "Adding lint",
      "Linting too",
      "Working · 1 step",
      "Built",
    ]);
    dispose();
  }));

it("keeps a stopped turn's line by its work when no reply followed", () =>
  createRoot((dispose) => {
    const { send, rows } = fixture();
    send(...prompt, reply("note", "Reading"), tool("read", "completed"));
    send({ ...base, type: "interrupted", itemId: "stop" });
    send({ ...base, type: "turn-completed", status: "cancelled" });
    expect(rows()).toEqual(["Worked · 1 step · 1 update", "notice"]);
    dispose();
  }));

it("counts a settled approval in the line and leaves an answered question in the conversation", () =>
  createRoot((dispose) => {
    const { send, rows, entries } = fixture();
    const asked = (type: string, id: string) => ({ ...base, type, itemId: id, requestId: id });
    send(
      ...prompt,
      { ...asked("approval-requested", "permission"), status: "pending" },
      { ...asked("approval-resolved", "permission"), status: "accepted" },
      { ...asked("input-requested", "question"), status: "pending" },
      { ...asked("input-resolved", "question"), status: "accepted" },
      final("done", "Built"),
    );
    expect(rows()).toEqual(["request", "Working · 1 request", "Built"]);
    expect(entries().find((entry) => entry.kind === "request")!.label).toBe("Question");
    dispose();
  }));

it.each([
  ["elicitation", "accepted", true],
  ["elicitation", "cancelled", false],
  ["elicitation", "decline", false],
  ["url", "accepted", false],
] as const)("only keeps replies following an accepted form (%s, %s)", (itemType, status, visible) =>
  createRoot((dispose) => {
    const { send, rows } = fixture();
    const request = { ...base, itemType, itemId: "q", requestId: "q" };
    send(
      ...prompt,
      { ...request, type: "input-requested", status: "pending" },
      reply("before", "Before"),
      { ...request, type: "input-resolved", status },
      reply("after", "After"),
      tool("run", "completed"),
      final("done", "Finished"),
      { ...base, type: "turn-completed" },
    );
    expect(rows()).not.toContain("Before");
    expect(rows().includes("After")).toBe(visible);
    send(
      { ...base, type: "user-message", turnId: "next", text: "New work" },
      { ...reply("other", "Next update"), turnId: "next" },
      { ...tool("other-tool", "completed"), turnId: "next" },
    );
    expect(rows()).not.toContain("Next update");
    dispose();
  }));

it("keeps a pending request under the line and folds it once answered", () =>
  createRoot((dispose) => {
    const { model, send, entries, rows } = fixture();
    const request = {
      ...base,
      type: "approval-requested",
      itemId: "permission",
      requestId: "permission",
      status: "pending",
    };
    send(...prompt, tool("read", "completed"), request);
    expect(entries().map((entry) => entry.kind)).toEqual(["message", "updates", "request"]);
    expect(entries()[model.transcript().pendingRowIndexes[0]!]!.label).toBe("Permission");
    send({ ...request, type: "approval-resolved", status: "accepted" }, tool("run", "completed"));
    expect(rows()).toEqual(["Working · 2 steps · 1 request"]);
    dispose();
  }));

it("keeps a turn's pending form after the reply and finding around its work disclosure", () =>
  createRoot((dispose) => {
    const { model, send } = fixture();
    send(
      ...prompt,
      tool("read", "completed"),
      final("result", "The earlier reply"),
      {
        ...base,
        type: "item-completed",
        itemId: "pin",
        itemType: "block",
        category: "finding",
        blockId: "cause",
      },
      { ...base, type: "input-requested", itemId: "ask", requestId: "ask", status: "pending" },
    );
    const visible = model.turns.transcript();
    expect(visible.entries.map((entry) => entry.kind)).toEqual([
      "message",
      "turn-work",
      "message",
      "findings",
      "request",
    ]);
    expect(visible.pendingRowIndexes).toEqual([4]);
    expect(visible.entries[1]!.turnWork?.pending).toBe("input");
    dispose();
  }));

it("updates hidden activity through canonical indexes and restores its output on expansion", () =>
  createRoot((dispose) => {
    const { model, send, entries, line } = fixture();
    send(reply("first", "Inspecting"), tool("read", "completed"), reply("latest", "Checking"));
    const id = line().id;
    const project = vi.spyOn(projection, "projectAgentTranscript");
    send(tool("read", "failed"));
    expect(project).not.toHaveBeenCalled();
    expect(entries().filter((entry) => entry.kind === "activity")).toHaveLength(0);
    model.setActivityExpanded(id, true);
    const activity = entries().find((entry) => entry.kind === "activity")!;
    const reader = activity.activityDetails!.retain();
    expect(reader.steps()[0]!.detailText).toBe("output of read");
    expect(reader.steps()[0]!.status).toBe("failed");
    send(reply("final", "Finished"));
    expect(line().updatesOpen).toBe(true);
    project.mockRestore();
    dispose();
  }));

it("gives each turn its own line, and a nested conversation its own", () =>
  createRoot((dispose) => {
    const { model, send, rows } = fixture();
    send(
      tool("one", "completed"),
      final("first-final", "First result"),
      { ...tool("two", "completed"), turnId: "second" },
      { ...final("second-final", "Second result"), turnId: "second" },
      { providerId: "acp", type: "side-conversation-started", conversationId: "btw", text: "Side" },
      { ...tool("side", "completed"), conversationId: "btw" },
      { ...final("side-final", "Side answer"), conversationId: "btw" },
    );
    expect(rows().filter((row) => row !== "aside")).toEqual([
      "Worked · 1 step",
      "First result",
      "Worked · 1 step",
      "Second result",
    ]);
    const child = model.conversation("btw")!;
    const kinds = () => child.asideEntries!.map((entry) => entry.kind);
    expect(kinds()).toEqual(["message", "updates", "message"]);
    model.setActivityExpanded(child.asideEntries![1]!.id, true);
    expect(kinds()).toEqual(["message", "updates", "activity", "message"]);
    expect(model.transcript().entries.filter((entry) => entry.updatesOpen)).toHaveLength(0);
    dispose();
  }));

it("retains completed subagents and their pending requests outside collapsed BTW history", () =>
  createRoot((dispose) => {
    const { model, send } = fixture();
    const child = (conversationId: string, type: string): AgentPaneUpdate => ({
      ...base,
      conversationId,
      threadId: conversationId,
      type,
    });
    send(
      { providerId: "acp", type: "side-conversation-started", conversationId: "btw" },
      { ...child("worker", "subagent-started"), parentItemId: "btw" },
      { ...child("nested", "subagent-started"), parentItemId: "worker" },
      { ...child("worker", "turn-completed"), status: "completed" },
      reply("final", "Done"),
    );
    const parent = model.conversation("btw")!.conversation!;
    expect(parent.transcript().entries).toHaveLength(0);
    expect(model.subagents().map((entry) => entry.conversationId)).toEqual(["worker", "nested"]);
    send({ ...child("nested", "turn-completed"), status: "completed" });
    expect(model.subagents()).toHaveLength(2);
    const request = {
      ...child("nested", "input-requested"),
      itemId: "question",
      requestId: "question",
      status: "pending",
    };
    send(request);
    expect(model.conversation("nested")!.pendingEntries).toHaveLength(1);
    expect(model.keyboardRequestKey()).not.toBeNull();
    expect(parent.transcript().pendingRowIndexes).toHaveLength(0);
    send({ ...request, type: "input-resolved", status: "accepted" });
    expect(model.conversation("nested")!.pendingEntries).toHaveLength(0);
    expect(model.keyboardRequestKey()).toBeNull();
    dispose();
  }));

it("opens a subagent's work line in its transcript and measures it", () =>
  createRoot((dispose) => {
    const { model, send } = fixture();
    send(
      { ...base, type: "subagent-started", conversationId: "child" },
      ...Array.from({ length: 8 }, (_, index) => ({
        ...tool(`child-${index}`, "completed"),
        conversationId: "child",
      })),
      { ...final("child-final", "Done"), conversationId: "child" },
      { ...base, conversationId: "child", type: "turn-completed", status: "completed" },
    );
    const child = model.conversation("child")!;
    const preview = () => child.asideEntries!;
    const height = child.conversation!.estimatedHeight;
    expect(preview().map((entry) => entry.kind)).toEqual(["updates", "message"]);
    model.setActivityExpanded(preview()[0]!.id, true);
    expect(preview().map((entry) => entry.kind)).toEqual(["updates", "activity", "message"]);
    expect(child.conversation!.estimatedHeight).toBeGreaterThan(height);
    model.setActivityExpanded(preview()[0]!.id, false);
    expect(child.conversation!.estimatedHeight).toBe(height);
    dispose();
  }));

it("never puts two workflow stages' work behind one line", () => {
  const work = (id: string, visit: string): AgentTranscriptEntry => ({
    id,
    visit,
    turnKey: "turn",
    kind: "activity",
    label: "Working",
    tone: "activity",
    actionMessage: null,
    detailCount: 1,
    details: [],
    status: null,
    streaming: false,
    summary: id,
    text: null,
  });
  const lines = presentUpdates(
    { ...emptyTranscript, entries: [work("a", "r/1"), work("b", "r/2")] },
    "folded",
    new Set(),
  ).entries;

  expect(lines.map((line) => [line.kind, line.visit])).toEqual([
    ["updates", "r/1"],
    ["updates", "r/2"],
  ]);

  // A BTW card asked mid-turn is in its stage, and doesn't split the stage's line.
  const { turnKey: _turn, ...card } = work("btw", "r/1");
  const aside: AgentTranscriptEntry = { ...card, kind: "aside" };
  const withAside = presentUpdates(
    { ...emptyTranscript, entries: [work("a", "r/1"), aside, work("b", "r/1")] },
    "folded",
    new Set(),
  ).entries;
  expect(withAside.map((line) => line.kind)).toEqual(["aside", "updates"]);
});
