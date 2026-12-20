import { createRoot, createSignal } from "solid-js";
import { describe, expect, it, vi } from "vitest";
import type { AgentPaneUpdate, ClientSession } from "../bridge";
import { AgentPaneAccumulator } from "./AgentPaneAccumulator";
import { createAgentPaneModel } from "./AgentPaneModel";
import { createTestAgentPaneModel } from "./AgentPaneTestModel";

vi.mock(
  "solid-js",
  async () => await vi.importActual<typeof import("solid-js")>("solid-js/dist/solid.js"),
);
vi.mock("../bridge", () => ({ registerSessionFeature: () => () => {} }));

const visit = (
  id: number,
  stage: string,
  state: string,
  ownConversation: boolean,
): AgentPaneUpdate => ({
  type: "workflow-visit",
  providerId: "acp",
  itemId: `visit:r-1/${id}`,
  visit: {
    run: "r-1",
    id,
    parent: 0,
    stage,
    kind: "work",
    task: 0,
    item: "",
    pass: 1,
    state: state as "done",
    summary: "",
    reason: "",
    role: null,
    ownConversation,
    startedAtMs: 0,
    endedAtMs: null,
    attempts: 0,
  },
});
const kickoff = (conversationId: string | null, visitId: number): AgentPaneUpdate => ({
  type: "user-message",
  providerId: "acp",
  conversationId,
  threadId: conversationId ?? "main",
  turnId: conversationId === null ? "1" : "2",
  itemId: `kickoff-${visitId}`,
  text: "do the stage",
  origin: { kind: "workflow", run: "r-1", visit: visitId, purpose: "stage" },
});
const reply = (conversationId: string | null, text: string): AgentPaneUpdate => ({
  type: "item-completed",
  providerId: "acp",
  conversationId,
  threadId: conversationId ?? "main",
  turnId: conversationId === null ? "1" : "2",
  itemId: `reply-${text}`,
  itemType: "agentMessage",
  text,
});
const stageConversation = {
  conversationId: "stage-2",
  isPrimaryThread: false,
  threadId: "stage-2",
} as const;

const history: AgentPaneUpdate[] = [
  {
    type: "workflow-run",
    providerId: "acp",
    itemId: "run:r-1",
    run: {
      id: "r-1",
      workflow: "basic-task",
      state: "running",
      startedAtMs: 0,
      endedAtMs: null,
      prompt: "",
      images: [],
    },
  },
  visit(1, "change", "done", false),
  kickoff(null, 1),
  {
    type: "item-completed",
    providerId: "acp",
    threadId: "main",
    turnId: "1",
    itemId: "tool-1",
    itemType: "tool",
    category: "execute",
    summary: "ls",
    status: "completed",
  },
  reply(null, "changed it"),
  {
    type: "turn-completed",
    providerId: "acp",
    threadId: "main",
    turnId: "1",
    status: "completed",
  },
  visit(2, "review", "running", true),
  {
    type: "side-conversation-started",
    providerId: "acp",
    ...stageConversation,
    summary: "review",
    text: "review",
    category: "workflow",
    status: "opening",
  },
  {
    type: "turn-started",
    providerId: "acp",
    ...stageConversation,
    turnId: "2",
    startedAtMs: 7,
  },
  kickoff("stage-2", 2),
  reply("stage-2", "reviewing"),
];

function fixture(held = false, progress: "all" | "folded" = "all") {
  const [fold, setFold] = createSignal(true);
  const model = createAgentPaneModel(
    {} as ClientSession,
    () => "all",
    () => progress,
    fold,
  );
  model.holdFolds(held);
  let flush = () => {};
  const accumulator = new AgentPaneAccumulator((callback) => {
    flush = callback;
  });
  accumulator.ingestBatch("pane", history, model.publish);
  flush();
  const drawn = () =>
    model
      .transcript()
      .entries.map((entry) =>
        entry.kind === "stage" ? `${entry.label}:${entry.railState}` : (entry.text ?? entry.kind),
      );
  const more = (updates: AgentPaneUpdate[]) => {
    accumulator.ingestBatch("pane", updates, model.publish);
    flush();
  };
  return { model, drawn, setFold, more };
}

describe("the pane model's workflow rail", () => {
  it.each([
    null,
    "stage-2",
  ])("keeps carried questions ahead of the keyboard target in conversation %s", (liveConversation) =>
    createRoot((dispose) => {
      const model = createTestAgentPaneModel({} as ClientSession);
      const ask = (conversation: string | null, id: string): AgentPaneUpdate => ({
        ...reply(conversation, id),
        type: "input-requested",
        itemType: "question",
        requestId: id,
        status: "pending",
      });
      const older = ask(null, "older");
      const newer = ask(liveConversation, "newer");
      model.replace([
        visit(1, "change", "done", false),
        kickoff(null, 1),
        older,
        ask(null, "second"),
        {
          type: "turn-completed",
          providerId: "acp",
          threadId: "main",
          turnId: "1",
          status: "completed",
        },
        visit(2, "review", "running", liveConversation !== null),
        ...(liveConversation === null
          ? []
          : [
              {
                type: "side-conversation-started",
                providerId: "acp",
                ...stageConversation,
                category: "workflow",
              },
            ]),
        kickoff(liveConversation, 2),
        newer,
      ]);
      const transcript = model.turns.transcript();
      const requests = transcript.pendingRowIndexes.map((index) => transcript.entries[index]!);
      expect(requests.map((entry) => entry.actionMessage?.requestId)).toEqual([
        "older",
        "second",
        "newer",
      ]);
      expect(requests.at(-1)!.id).toBe(model.keyboardRequestKey());
      expect(requests[0]!.railFrame).toBeUndefined();
      expect(requests.at(-1)!.railFrame?.tone).toBe("live");
      dispose();
    }));

  it("keeps a later step's reply and notice in order when the asking step opens", () =>
    createRoot((dispose) => {
      const model = createTestAgentPaneModel({} as ClientSession);
      const ask = {
        ...reply(null, "question"),
        type: "input-requested",
        itemType: "elicitation",
        requestId: "a",
        status: "pending",
      };
      const completed = {
        providerId: "acp",
        type: "turn-completed",
        threadId: "main",
        turnId: "1",
      };
      const warning = {
        type: "warning",
        providerId: "acp",
        threadId: "main",
        turnId: "2",
        summary: "Check settings",
        ordinal: 9,
        generation: 1,
        revision: 1,
        textOffset: 0,
        textLength: 0,
      };
      model.replace([
        visit(1, "change", "done", false),
        kickoff(null, 1),
        ask,
        completed,
        visit(2, "review", "done", false),
        { ...kickoff(null, 2), turnId: "2" },
        { ...ask, type: "input-resolved", status: "accepted" },
        { ...reply(null, "Compact selected"), turnId: "2" },
        warning,
        { ...completed, turnId: "2" },
        visit(3, "publish", "running", false),
        { ...kickoff(null, 3), turnId: "3" },
        { ...reply(null, "Publishing"), turnId: "3" },
      ]);
      for (const open of [false, true]) {
        model.setStageOpen("r-1/1", open);
        const rows = model.turns.transcript().entries;
        expect(rows.filter((row) => row.kind === "request")).toHaveLength(1);
        expect(
          rows
            .filter((row) => row.afterAnswer)
            .map((row) => [row.fromStage, row.text ?? row.summary]),
        ).toEqual([
          ["review", "Compact selected"],
          ["review", "Check settings"],
        ]);
        expect(rows.findIndex((row) => row.summary === "Check settings")).toBeLessThan(
          rows.findIndex((row) => row.label === "publish"),
        );
      }
      dispose();
    }));

  it("draws a stage's own conversation after its row instead of as a card, and folds a finished stage", () =>
    createRoot((dispose) => {
      const { drawn } = fixture();
      expect(drawn()).toEqual(["run", "change:folded", "review:live", "reviewing"]);
      dispose();
    }));

  it("opens a folded stage on request and folds nothing with folding off", () =>
    createRoot((dispose) => {
      const { model, drawn, setFold } = fixture();
      model.setStageOpen("r-1/1", true);
      expect(drawn()).toEqual([
        "run",
        "change:opened",
        "activity",
        "changed it",
        "review:live",
        "reviewing",
      ]);
      expect(model.transcript().entries[2]!.railFrame?.tone).toBe("past");
      model.setStageOpen("r-1/1", false);
      setFold(false);
      expect(drawn()).toEqual([
        "run",
        "change:open",
        "activity",
        "changed it",
        "review:live",
        "reviewing",
      ]);
      expect(model.transcript().entries[1]!.railFold).toBeUndefined();
      dispose();
    }));

  it("folds a stage revealed while it worked once it finishes, and opens one revealed while folded", () =>
    createRoot((dispose) => {
      const { model, drawn, more } = fixture();
      expect(model.revealStage("r-1/2")).toBe(true);
      more([
        {
          type: "turn-completed",
          providerId: "acp",
          ...stageConversation,
          turnId: "2",
          status: "completed",
        },
        visit(2, "review", "done", true),
        visit(3, "publish", "running", false),
      ]);
      expect(drawn()).toEqual(["run", "change:folded", "review:folded", "publish:live"]);
      expect(model.revealStage("r-1/1")).toBe(true);
      expect(drawn()).toEqual([
        "run",
        "change:opened",
        "activity",
        "changed it",
        "review:folded",
        "publish:live",
      ]);
      dispose();
    }));

  it("folds a stage's work line with it when progress is folded", () =>
    createRoot((dispose) => {
      const { model, drawn } = fixture(false, "folded");
      expect(drawn()).toEqual(["run", "change:folded", "review:live", "reviewing"]);
      model.setStageOpen("r-1/1", true);
      expect(model.transcript().entries.map((entry) => entry.kind)).toContain("updates");
      dispose();
    }));

  it("names the working stage's row on the working line", () =>
    createRoot((dispose) => {
      const { model } = fixture();
      const review = model.transcript().entries.find((entry) => entry.label === "review")!;
      // The working line sits in the stage conversation's own turn, kept apart from main's turns.
      expect(model.working()).toEqual({
        turnId: "r-1/2:2",
        card: "review",
        entryId: review.id,
        pending: null,
        startedAt: 7,
      });
      dispose();
    }));

  // Main's turn 1 is the folded change stage; the review stage works in turn 2 of its own conversation.
  const subagent = (id: string, parent: string | null): AgentPaneUpdate => ({
    type: "subagent-started",
    providerId: "acp",
    conversationId: id,
    parentItemId: parent,
    anchorTurnId: "1",
    summary: id,
    text: id,
  });
  const inSubagent = (
    id: string,
    type: string,
    rest: Partial<AgentPaneUpdate>,
  ): AgentPaneUpdate => ({
    type,
    providerId: "acp",
    conversationId: id,
    threadId: id,
    turnId: "1",
    ...rest,
  });
  const workLines = (model: Pick<ReturnType<typeof fixture>["model"], "turns">) =>
    model.turns
      .transcript()
      .entries.flatMap((entry) =>
        entry.turnWork ? [`${entry.id} ${entry.label} ${entry.turnWork.agents}`] : [],
      );
  const reviewing = "turn-work:r-1/2:2 Working";

  it("draws a folded stage's subagent a line only while it works or waits on the user", () =>
    createRoot((dispose) => {
      const { model, more } = fixture();
      more([subagent("sub-1", null), inSubagent("sub-1", "turn-started", {})]);
      expect(workLines(model)).toEqual([`${reviewing} 0`, "turn-work:1 Background work 1"]);
      more([
        inSubagent("sub-1", "approval-requested", {
          itemId: "ask",
          requestId: "ask",
          status: "pending",
          summary: "Run: ls",
        }),
      ]);
      expect(model.turns.transcript().pendingRowIndexes).toHaveLength(1);
      more([
        inSubagent("sub-1", "approval-resolved", { itemId: "ask", status: "accept" }),
        inSubagent("sub-1", "turn-completed", { status: "completed" }),
      ]);
      expect(workLines(model)).toEqual([`${reviewing} 0`]);
      model.setStageOpen("r-1/1", true);
      expect(workLines(model)).toEqual(["turn-work:1 Worked 1", `${reviewing} 0`]);
      dispose();
    }));

  it("counts a subagent on the line of the stage whose own conversation started it", () =>
    createRoot((dispose) => {
      const { model, more } = fixture();
      more([subagent("sub-2", "stage-2")]);
      expect(workLines(model)).toEqual([`${reviewing} 1`]);
      dispose();
    }));

  it("marks a stage conversation's reply overtaken once its next turn starts", () =>
    createRoot((dispose) => {
      const { model, more } = fixture();
      const reply = model.transcript().entries.find((entry) => entry.text === "reviewing")!.id;
      expect(model.overtakenReply(reply)).toBe(false);
      more([
        { type: "turn-completed", providerId: "acp", ...stageConversation, turnId: "2" },
        { type: "turn-started", providerId: "acp", ...stageConversation, turnId: "3" },
      ]);
      expect(model.overtakenReply(reply)).toBe(true);
      dispose();
    }));

  it("moves a subagent to its stage's line once the stage's rows load", () =>
    createRoot((dispose) => {
      const model = createTestAgentPaneModel({} as ClientSession);
      const tail = [subagent("sub-3", "stage-2"), inSubagent("sub-3", "turn-started", {})];
      model.replace(tail);
      model.replace([...history, ...tail]);
      expect(workLines(model)).toEqual([`${reviewing} 1`]);
      dispose();
    }));

  it("keeps a stage open that became foldable while the reader was away from the bottom, until they return", () =>
    createRoot((dispose) => {
      const { model, drawn } = fixture(true);
      expect(drawn()).toEqual([
        "run",
        "change:open",
        "activity",
        "changed it",
        "review:live",
        "reviewing",
      ]);
      model.holdFolds(false);
      expect(drawn()).toEqual(["run", "change:folded", "review:live", "reviewing"]);
      model.holdFolds(true);
      expect(drawn()).toEqual(["run", "change:folded", "review:live", "reviewing"]);
      dispose();
    }));
});
