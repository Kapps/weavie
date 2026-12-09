import { createRoot } from "solid-js";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { AgentPaneUpdate, ClientSession } from "../bridge";
import { createTestAgentPaneModel as createAgentPaneModel } from "./AgentPaneTestModel";

const transcriptCalls = vi.hoisted(() => vi.fn());

vi.mock("solid-js", async () => await vi.importActual("solid-js/dist/solid.js"));
vi.mock("../bridge", () => ({ registerSessionFeature: () => () => {} }));

vi.mock("./AgentPaneMessages", async (importOriginal) => {
  const actual = await importOriginal<typeof import("./AgentPaneMessages")>();
  return {
    ...actual,
    projectAgentTranscript: (...args: Parameters<typeof actual.projectAgentTranscript>) => {
      const [updates] = args;
      transcriptCalls(updates.length);
      return actual.projectAgentTranscript(...args);
    },
  };
});

describe("agent pane model isolation", () => {
  beforeEach(() => transcriptCalls.mockClear());

  it("preserves live output through history completion and clears it on reload", () => {
    createRoot((dispose) => {
      const model = createAgentPaneModel({} as ClientSession);
      const answer = message("answer", "Streamed answer");
      model.noteLive();
      model.publish([answer], [answer]);
      expect(model.live() && model.transcript().latestResultIndex).toBe(0);

      model.setHistoryComplete(true);
      expect(model.live() && model.transcript().latestResultIndex).toBe(0);

      model.setHistoryComplete(false);
      model.replace([answer]);
      model.setHistoryComplete(true);
      expect(model.live()).toBe(false);
      dispose();
    });
  });

  it("keeps surviving walkthrough heights through partial history and forgets removed questions on completion", () => {
    createRoot((dispose) => {
      const model = createAgentPaneModel({} as ClientSession);
      const question = (id: string): AgentPaneUpdate => ({
        type: "side-conversation-started",
        providerId: "acp",
        conversationId: id,
        text: id,
        anchor: { conversationId: null, blockId: "tour", place: "gist", quote: "code", card: id },
      });
      const kept = question("kept");
      const removed = question("removed");
      model.replace([kept, removed]);
      model.setHistoryComplete(true);
      model.questions()[0]!.height[1](280);
      model.questions()[1]!.height[1](360);

      model.setHistoryComplete(false);
      model.reset();
      model.replace([message("recent", "First history batch")]);
      expect(model.questions()).toHaveLength(0);
      model.replace([kept]);
      expect(model.questions()[0]!.height[0]()).toBe(280);
      model.setHistoryComplete(true);

      model.replace([kept, removed]);
      expect(model.questions().map((q) => q.height[0]())).toEqual([280, null]);
      dispose();
    });
  });

  it("projects a background transcript before the session is selected", () => {
    createRoot((dispose) => {
      const model = createAgentPaneModel({} as ClientSession);
      const first = message("first", "First answer");
      model.replace([first]);

      expect(model.transcript().entries.map((entry) => entry.text)).toEqual(["First answer"]);

      const second = message("second", "Second answer");
      model.replace([first, second]);
      expect(model.transcript().entries.map((entry) => entry.text)).toEqual([
        "First answer",
        "Second answer",
      ]);
      dispose();
    });
  });

  it("keeps another session's projected state unchanged", () => {
    createRoot((dispose) => {
      const foreground = createAgentPaneModel({} as ClientSession);
      const background = createAgentPaneModel({} as ClientSession);
      foreground.replace([message("first", "First answer")]);
      const foregroundTranscript = foreground.transcript();

      const second = message("second", "Second answer");
      background.replace([second]);

      expect(background.transcript().entries.map((entry) => entry.text)).toEqual(["Second answer"]);
      expect(foreground.transcript()).toBe(foregroundTranscript);
      dispose();
    });
  });

  it("updates an established activity from changed items without refolding history", () => {
    createRoot((dispose) => {
      const model = createAgentPaneModel({} as ClientSession);
      const updates: AgentPaneUpdate[] = [
        { type: "user-message", providerId: "acp", turnId: "turn-1", text: "Work" },
        { ...command("command-0"), type: "item-started", status: "inProgress" },
      ];
      model.replace(updates);
      transcriptCalls.mockClear();
      const completed = command("command-0");
      updates[1] = completed;
      model.publish([...updates], [completed]);

      for (let index = 1; index < 1_000; index += 1) {
        const next = command(`command-${index}`);
        updates.push(next);
        model.publish([...updates], [next]);
      }

      expect(transcriptCalls).not.toHaveBeenCalled();
      expect(model.transcript().entries[1]?.summary).toBe("ran 1000 commands");
      expect(model.transcript().entries[1]?.detailCount).toBe(1_000);
      expect(model.transcript().entries[1]?.details).toEqual([]);
      expect(model.activityStep("command-500")?.label).toContain("command-500");
      expect(model.activityStep("command-missing")).toBeUndefined();
      const reader = model.transcript().entries[1]!.activityDetails!.retain();
      expect(reader.steps()).toHaveLength(1_000);
      reader.release();
      expect(model.transcript().entries[1]?.details).toEqual([]);
      dispose();
    });
  });

  it("expands each side history independently and preserves it as concurrent output arrives", () => {
    createRoot((dispose) => {
      const model = createAgentPaneModel({} as ClientSession);
      const updates: AgentPaneUpdate[] = ["first", "second"].flatMap((conversationId) => [
        {
          type: "side-conversation-started",
          providerId: "acp",
          conversationId,
          anchorTurnId: "0",
          text: conversationId,
        },
        {
          ...command("shared-item"),
          conversationId,
          threadId: conversationId,
          text: `${conversationId} output`,
        },
      ]);
      model.replace(updates);
      const activity = (index: number) =>
        model
          .transcript()
          .entries[index]!.asideEntries!.find((entry) => entry.kind === "activity")!;
      expect(activity(0).details).toEqual([]);
      expect(activity(1).details).toEqual([]);
      const first = activity(0).activityDetails!.retain();
      expect(first.steps()[0]?.detailText).toBe("first output");
      expect(activity(1).details).toEqual([]);
      const second = activity(1).activityDetails!.retain();
      expect(second.steps()[0]?.detailText).toBe("second output");
      const next = { ...updates[1]!, text: "first updated output" };
      updates[1] = next;
      model.publish([...updates], [next]);
      expect(first.steps()[0]?.detailText).toBe("first updated output");
      expect(second.steps()[0]?.detailText).toBe("second output");
      first.release();
      expect(activity(0).details).toEqual([]);
      expect(second.steps()[0]?.detailText).toBe("second output");
      dispose();
    });
  });

  it("keeps the latest remaining running step after a newer one completes incrementally", () => {
    createRoot((dispose) => {
      const model = createAgentPaneModel({} as ClientSession);
      const first = { ...command("command-1"), type: "item-started", status: "inProgress" };
      const second = { ...command("command-2"), type: "item-started", status: "inProgress" };
      const updates: AgentPaneUpdate[] = [
        { type: "user-message", providerId: "acp", turnId: "turn-1", text: "Work" },
        first,
        second,
      ];
      model.replace(updates);
      expect(model.transcript().entries[1]?.summary).toBe("running command: command-2");

      const completed = command("command-2");
      updates[2] = completed;
      model.publish([...updates], [completed]);

      expect(model.transcript().entries[1]?.summary).toBe("running command: command-1");
      dispose();
    });
  });

  it("updates streaming command output without refolding history", () => {
    createRoot((dispose) => {
      const model = createAgentPaneModel({} as ClientSession);
      const updates: AgentPaneUpdate[] = [
        { type: "user-message", providerId: "acp", turnId: "turn-1", text: "Work" },
        { ...command("command-1"), type: "item-started", status: "inProgress" },
      ];
      model.replace(updates);
      transcriptCalls.mockClear();

      for (let index = 1; index < 1_000; index += 1) {
        const delta: AgentPaneUpdate = {
          ...command("command-1"),
          type: "command-output-delta",
          status: "inProgress",
          text: "x".repeat(index),
        };
        updates[1] = delta;
        model.publish([...updates], [delta]);
      }

      expect(transcriptCalls).not.toHaveBeenCalled();
      expect(model.transcript().entries[1]?.details).toEqual([]);
      const reader = model.transcript().entries[1]!.activityDetails!.retain();
      expect(reader.steps()[0]).toMatchObject({
        detailText: "x".repeat(999),
        status: "running",
      });
      const finalDelta: AgentPaneUpdate = {
        ...command("command-1"),
        type: "command-output-delta",
        status: "inProgress",
        text: "x".repeat(1_000),
      };
      updates[1] = finalDelta;
      model.publish([...updates], [finalDelta]);
      expect(reader.steps()[0]).toMatchObject({
        detailText: "x".repeat(1_000),
        status: "running",
      });
      dispose();
    });
  });

  it("promotes a completed plan out of an established activity", () => {
    createRoot((dispose) => {
      const model = createAgentPaneModel({} as ClientSession);
      const updates: AgentPaneUpdate[] = [
        { type: "user-message", providerId: "acp", turnId: "turn-1", text: "Plan" },
        command("command-1"),
      ];
      model.replace(updates);
      const draft = plan("plan-delta", "# Draft plan");
      updates.push(draft);
      model.publish([...updates], [draft]);
      transcriptCalls.mockClear();

      for (let index = 1; index <= 100; index += 1) {
        const delta = plan("plan-delta", `# Draft plan ${index}`);
        updates[2] = delta;
        model.publish([...updates], [delta]);
      }
      expect(transcriptCalls).not.toHaveBeenCalled();

      const completed = plan("item-completed", "# Final plan");
      updates[2] = completed;
      model.publish([...updates], [completed]);

      expect(transcriptCalls).toHaveBeenCalledTimes(1);
      expect(model.transcript().entries.find((entry) => entry.kind === "plan")).toMatchObject({
        label: "Plan",
        summary: "Ready to review in the editor",
      });
      dispose();
    });
  });
});

function message(itemId: string, text: string): AgentPaneUpdate {
  return {
    type: "item-completed",
    providerId: "acp",
    itemId,
    itemType: "agentMessage",
    status: "completed",
    text,
  };
}

function command(itemId: string): AgentPaneUpdate {
  return {
    type: "item-completed",
    providerId: "acp",
    turnId: "turn-1",
    itemId,
    itemType: "commandExecution",
    status: "completed",
    summary: itemId,
  };
}

function plan(type: "item-completed" | "plan-delta", text: string): AgentPaneUpdate {
  return {
    type,
    providerId: "acp",
    threadId: "thread-1",
    turnId: "turn-1",
    itemId: "plan-1",
    itemType: "plan",
    status: type === "item-completed" ? "completed" : "inProgress",
    text,
  };
}
