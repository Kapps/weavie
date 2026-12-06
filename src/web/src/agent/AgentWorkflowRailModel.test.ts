import { createRoot, createSignal } from "solid-js";
import { describe, expect, it, vi } from "vitest";
import type { AgentPaneUpdate, ClientSession } from "../bridge";
import { AgentPaneAccumulator } from "./AgentPaneAccumulator";
import { createAgentPaneModel } from "./AgentPaneModel";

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
  turnId: "1",
  itemId: `kickoff-${visitId}`,
  text: "do the stage",
  origin: { kind: "workflow", run: "r-1", visit: visitId, purpose: "stage" },
});
const reply = (conversationId: string | null, text: string): AgentPaneUpdate => ({
  type: "item-completed",
  providerId: "acp",
  conversationId,
  threadId: conversationId ?? "main",
  turnId: "1",
  itemId: `reply-${text}`,
  itemType: "agentMessage",
  text,
});
const stageConversation = {
  conversationId: "stage-2",
  isPrimaryThread: false,
  threadId: "stage-2",
} as const;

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
  accumulator.ingestBatch(
    "pane",
    [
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
        turnId: "1",
        startedAtMs: 7,
      },
      kickoff("stage-2", 2),
      reply("stage-2", "reviewing"),
    ],
    model.publish,
  );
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
      expect(model.transcript().entries[2]!.railPanel).toBe(true);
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
      expect(model.transcript().entries[2]!.railPanel).toBeUndefined();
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
          turnId: "1",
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
        turnId: "r-1/2:1",
        card: "review",
        entryId: review.id,
        pending: null,
        startedAt: 7,
      });
      dispose();
    }));

  const subagent = (id: string, parent: string | null): AgentPaneUpdate => ({
    type: "subagent-started",
    providerId: "acp",
    conversationId: id,
    parentItemId: parent,
    anchorTurnId: "1",
    summary: id,
    text: id,
  });
  const workLines = (model: ReturnType<typeof fixture>["model"]) =>
    model.turns
      .transcript()
      .entries.flatMap((entry) =>
        entry.turnWork ? [`${entry.id} ${entry.label} ${entry.turnWork.agents}`] : [],
      );

  it("draws no work line for a folded stage's subagent", () =>
    createRoot((dispose) => {
      const { model, more } = fixture();
      more([subagent("sub-1", null)]);
      expect(workLines(model)).toEqual(["turn-work:r-1/2:1 Working 0"]);
      model.setStageOpen("r-1/1", true);
      expect(workLines(model)).toEqual([
        "turn-work:1 Background work 1",
        "turn-work:r-1/2:1 Working 0",
      ]);
      dispose();
    }));

  it("counts a subagent on the line of the stage whose own conversation started it", () =>
    createRoot((dispose) => {
      const { model, more } = fixture();
      more([subagent("sub-2", "stage-2")]);
      expect(workLines(model)).toEqual(["turn-work:r-1/2:1 Working 1"]);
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
