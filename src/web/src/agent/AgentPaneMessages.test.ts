import { describe, expect, it, vi } from "vitest";
import type { AgentPaneUpdate } from "../bridge";
import { ProjectedAgentActivity } from "./AgentPaneActivitySummary";
import { projectAgentTranscript } from "./AgentPaneMessages";
import { toAgentTranscript as projectFixture } from "./AgentPaneTestModel";

function toAgentTranscript(messages: readonly AgentPaneUpdate[]) {
  return projectFixture(
    messages.map((message) =>
      message.type.endsWith("-requested") && message.requestId === undefined
        ? { ...message, requestId: message.itemId ?? null }
        : message,
    ),
  );
}

describe("toAgentTranscript", () => {
  it("gives a prompt its anchor and its card's last state, wherever that state's row sits", () => {
    const anchor = { path: "/w/a.ts", place: "1:1-1:4", quote: "a()", card: "u1" };
    const state = (status: string) => ({
      type: "reply-card",
      providerId: "acp",
      itemId: "u1",
      status,
    });
    const prompt = (itemId: string, turnId: string) => ({
      type: "user-message",
      providerId: "acp",
      turnId,
      itemId,
      text: itemId,
      anchor,
    });
    const entries = toAgentTranscript([
      state("dismissed"),
      prompt("u1", "1"),
      state("collapsed"),
      prompt("u2", "2"),
    ]);
    expect(
      entries.map(({ submissionId, anchor, replyCard }) => ({ submissionId, anchor, replyCard })),
    ).toEqual([
      { submissionId: "u1", anchor, replyCard: "collapsed" },
      { submissionId: "u2", anchor, replyCard: undefined },
    ]);
  });

  it("shows a plan review and the plan it became as one entry carrying the outcome", () => {
    const item = { providerId: "fake", threadId: "t", turnId: "1", itemId: "plan:plan-mode:x" };
    const review = { ...item, type: "approval-requested", itemType: "plan-review", requestId: "0" };
    const resolved = {
      ...item,
      type: "approval-resolved",
      requestId: "0",
      status: "Approved · Yes",
    };
    const plan = { ...item, type: "item-completed", itemType: "plan", text: "# Plan" };

    const [pending] = toAgentTranscript([{ ...review, status: "pending" }]);
    expect(pending).toMatchObject({ tone: "pending", summary: "Ready to review in the editor" });
    expect(toAgentTranscript([plan, resolved])).toEqual([
      expect.objectContaining({ kind: "plan", status: "Approved · Yes", summary: null }),
    ]);
    const [declined] = toAgentTranscript([review, { ...resolved, status: "Declined · No" }]);
    expect(declined).toMatchObject({ tone: "system", status: "Declined · No", summary: null });
  });

  it("shows an attached selection as a labelled row that opens to its values", () => {
    const [prompt, selection] = toAgentTranscript([
      { type: "user-message", providerId: "acp", turnId: "1", itemId: "s", text: "why?" },
      {
        type: "user-selection",
        providerId: "acp",
        turnId: "1",
        itemId: "sel-1",
        summary: "p95 · 14:18",
        text: "time,now",
        status: "submitted",
      },
    ]);

    expect(prompt).toMatchObject({ turnStart: true });
    expect(selection).toMatchObject({
      kind: "message",
      tone: "user",
      label: "Selection",
      summary: "p95 · 14:18",
      text: null,
      actionMessage: { type: "user-selection", text: "time,now" },
    });
    expect(selection?.turnStart).toBeUndefined();
  });

  it("starts a turn with a selection-only prompt", () => {
    const [selection] = toAgentTranscript([
      {
        type: "user-selection",
        providerId: "acp",
        turnId: "2",
        itemId: "sel",
        summary: "rows",
        text: "a",
      },
    ]);
    expect(selection).toMatchObject({ label: "Selection", turnStart: true });
  });

  it("renders provider commands as command turns", () => {
    const transcript = toAgentTranscript([
      { type: "user-command", providerId: "acp", turnId: "1", text: "/compact" },
      {
        type: "item-completed",
        providerId: "acp",
        turnId: "1",
        itemType: "agentMessage",
        text: "Done",
      },
    ]);

    expect(transcript[0]).toMatchObject({ label: "Command", text: "/compact", turnStart: true });
  });

  it("heads a prompt the user did not type with its origin", () => {
    const origin = { kind: "session", id: "feat/auth", title: "auth refactor" } as const;
    const transcript = toAgentTranscript([
      { type: "user-message", providerId: "acp", turnId: "1", text: "ping", origin },
      { type: "user-steer", providerId: "acp", turnId: "1", text: "also", origin },
      {
        type: "user-message",
        providerId: "acp",
        turnId: "2",
        text: "red",
        origin: { kind: "script", names: ["ci", "deploy"] },
      },
      { type: "user-message", providerId: "acp", turnId: "2", text: "mine" },
    ]);

    expect(transcript.map((entry) => [entry.label, entry.text])).toEqual([
      ["From auth refactor", "ping"],
      ["From auth refactor", "also"],
      ["Script: ci, deploy", "red"],
      ["You", "mine"],
    ]);
  });

  it("marks only primary prompts as rewind points", () => {
    const transcript = toAgentTranscript([
      { type: "user-message", providerId: "acp", turnId: "1", text: "alpha" },
      { type: "user-command", providerId: "acp", turnId: "2", text: "/compact" },
      { type: "user-steer", providerId: "acp", turnId: "2", text: "steer" },
    ]);

    expect(transcript.map((entry) => entry.promptTurnId)).toEqual(["1", "2", undefined]);
  });

  it("groups a side conversation at its first recorded position without mixing primary turns", () => {
    const conversation = {
      conversationId: "aside-1",
      anchorTurnId: "1",
      isPrimaryThread: false,
    } as const;
    const transcript = toAgentTranscript([
      { type: "user-message", providerId: "acp", turnId: "1", text: "Main question" },
      {
        type: "item-completed",
        providerId: "acp",
        turnId: "1",
        itemId: "main-answer",
        itemType: "agentMessage",
        text: "Main answer",
      },
      { type: "status", providerId: "acp", status: "working" },
      {
        type: "warning",
        providerId: "acp",
        turnId: "1",
        itemId: "main-warning",
        text: "Main tail",
      },
      { type: "user-message", providerId: "acp", turnId: "2", text: "Continue main" },
      {
        ...conversation,
        type: "side-conversation-started",
        providerId: "acp",
        text: "Why?",
        status: "forking",
      },
      {
        ...conversation,
        type: "user-message",
        providerId: "acp",
        threadId: "fork-1",
        turnId: "1",
        itemId: "aside-question",
        text: "Why?",
      },
      {
        ...conversation,
        type: "item-completed",
        providerId: "acp",
        threadId: "fork-1",
        turnId: "1",
        itemId: "aside-answer",
        itemType: "agentMessage",
        text: "Because context matters.",
      },
      {
        ...conversation,
        type: "turn-completed",
        providerId: "acp",
        threadId: "fork-1",
        turnId: "1",
      },
    ]);

    expect(transcript.map((entry) => entry.kind)).toEqual([
      "message",
      "message",
      "notice",
      "message",
      "aside",
    ]);
    expect(transcript[4]).toMatchObject({
      conversationId: "aside-1",
      asideActive: false,
      asideReplyable: true,
      status: null,
    });
    expect(transcript[4]?.asideEntries?.map((entry) => entry.text)).toEqual([
      "Why?",
      "Because context matters.",
    ]);
  });

  it("keeps BTW opened before the first primary turn above later primary messages", () => {
    const transcript = toAgentTranscript([
      {
        type: "side-conversation-started",
        providerId: "acp",
        conversationId: "first-aside",
        anchorTurnId: "0",
        text: "Remember 3",
      },
      { type: "user-message", providerId: "acp", turnId: "1", text: "Primary begins" },
    ]);

    expect(transcript.map((entry) => entry.kind)).toEqual(["aside", "message"]);
    expect(transcript[0]?.asideEntries?.[0]?.text).toBe("Remember 3");
  });

  it("keeps a side conversation active through background work and pending input", () => {
    const conversation = {
      conversationId: "aside-1",
      anchorTurnId: "1",
      isPrimaryThread: false,
      providerId: "acp",
      threadId: "fork-1",
      turnId: "1",
    } as const;
    const background = toAgentTranscript([
      { type: "user-message", providerId: "acp", turnId: "1", text: "Main question" },
      { ...conversation, type: "side-conversation-started", text: "Why?", status: "ready" },
      {
        ...conversation,
        type: "item-started",
        itemId: "background",
        itemType: "tool",
        status: "in_progress",
      },
      { ...conversation, type: "turn-completed" },
    ]);
    const input = toAgentTranscript([
      { type: "user-message", providerId: "acp", turnId: "1", text: "Main question" },
      { ...conversation, type: "side-conversation-started", text: "Why?", status: "ready" },
      { ...conversation, type: "turn-completed" },
      {
        ...conversation,
        type: "authentication-requested",
        itemId: "authentication:1",
        requestId: "authentication:1",
      },
    ]);
    const nonterminalError = toAgentTranscript([
      { type: "user-message", providerId: "acp", turnId: "1", text: "Main question" },
      { ...conversation, type: "side-conversation-started", text: "Why?", status: "ready" },
      { ...conversation, type: "turn-started" },
      { ...conversation, type: "error", text: "One operation failed" },
    ]);

    for (const transcript of [background, input, nonterminalError])
      expect(transcript[1]).toMatchObject({
        kind: "aside",
        asideActive: true,
        asideReplyable: true,
      });
  });

  it("uses the latest side turn for recoverable failure and reply state", () => {
    const conversation = {
      conversationId: "aside-1",
      anchorTurnId: "1",
      isPrimaryThread: false,
      providerId: "acp",
      threadId: "fork-1",
    } as const;
    const recovered = toAgentTranscript([
      { type: "user-message", providerId: "acp", turnId: "1", text: "Main question" },
      { ...conversation, type: "side-conversation-started", text: "Why?", status: "forking" },
      { ...conversation, type: "turn-started", turnId: "1" },
      { ...conversation, type: "error", turnId: "1", text: "First attempt failed" },
      { ...conversation, type: "turn-completed", turnId: "1", status: "failed" },
      { ...conversation, type: "turn-started", turnId: "2" },
      { ...conversation, type: "turn-completed", turnId: "2", status: "end_turn" },
    ]);
    const terminal = toAgentTranscript([
      { type: "user-message", providerId: "acp", turnId: "1", text: "Main question" },
      { ...conversation, type: "side-conversation-started", text: "Why?", status: "forking" },
      { ...conversation, type: "side-conversation-failed", status: "failed" },
    ]);

    expect(recovered[1]).toMatchObject({
      kind: "aside",
      asideActive: false,
      asideReplyable: true,
      status: null,
    });
    expect(terminal[1]).toMatchObject({
      kind: "aside",
      asideActive: false,
      asideReplyable: false,
      status: "failed",
    });
  });

  it("summarizes a tool-heavy turn once after all steps are collected", () => {
    const summary = vi.spyOn(ProjectedAgentActivity.prototype, "summary");
    const materialize = vi.spyOn(ProjectedAgentActivity.prototype, "materialize");
    const count = 15_000;
    const turnId = "long-turn";
    const projection = projectAgentTranscript(
      [
        { type: "user-message", providerId: "acp", turnId, text: "Do the long task" },
        ...Array.from<unknown, AgentPaneUpdate>({ length: count }, (_, index) => ({
          type: "item-completed",
          providerId: "acp",
          turnId,
          itemId: `command-${index}`,
          itemType: "commandExecution",
          status: "completed",
          summary: `command ${index}`,
        })),
      ],
      new Map(),
      false,
    );

    const transcript = projection.entries;
    expect(summary).toHaveBeenCalledTimes(1);
    expect(materialize).not.toHaveBeenCalled();
    expect(transcript).toHaveLength(2);
    expect(transcript[1]?.summary).toBe(`ran ${count} commands`);
    expect(transcript[1]?.detailCount).toBe(count);
    expect(transcript[1]?.details).toEqual([]);
    expect(
      projection.segments.groups.get(transcript[1]!.id)?.projection.materialize(),
    ).toHaveLength(count);
    summary.mockRestore();
    materialize.mockRestore();
  });

  it("projects protocol chatter into a dense working transcript", () => {
    const messages: AgentPaneUpdate[] = [
      { type: "approval-resolved", providerId: "acp", itemId: "approval-1", status: "accept" },
      { type: "approval-resolved", providerId: "acp", itemId: "approval-1", status: "resolved" },
      { type: "status", providerId: "acp", status: "" },
      {
        type: "item-completed",
        providerId: "acp",
        itemId: "cmd-1",
        itemType: "commandExecution",
        summary: "git status --short --branch",
        status: "completed",
      },
      {
        type: "item-completed",
        providerId: "acp",
        itemId: "msg-1",
        itemType: "agentMessage",
        text: "You're on branch `test/acp-4`.",
        status: "completed",
      },
      { type: "turn-completed", providerId: "acp", status: "completed" },
    ];

    const transcript = toAgentTranscript(messages);

    expect(transcript.map((entry) => [entry.kind, entry.label, entry.status])).toEqual([
      ["activity", "Working", null],
      ["message", "Agent", null],
    ]);
    expect(transcript[0]?.summary).toBe("ran 1 command");
    expect(transcript[0]?.details).toHaveLength(1);
    expect(transcript[1]?.text).toBe("You're on branch `test/acp-4`.");
  });

  it("resolves approval rows in place", () => {
    const transcript = toAgentTranscript([
      {
        type: "approval-requested",
        providerId: "acp",
        itemId: "approval-1",
        summary: "Run git status?",
        status: "pending",
      },
      { type: "approval-resolved", providerId: "acp", itemId: "approval-1", status: "accept" },
    ]);

    expect(transcript).toHaveLength(1);
    expect(transcript[0]?.kind).toBe("request");
    expect(transcript[0]?.label).toBe("Permission");
    expect(transcript[0]?.status).toBe("accepted");
  });

  it("replaces a started step with the completed state for the same item", () => {
    const transcript = toAgentTranscript([
      {
        type: "item-started",
        providerId: "acp",
        itemId: "cmd-1",
        itemType: "commandExecution",
        summary: "git status",
        status: "inProgress",
      },
      {
        type: "item-completed",
        providerId: "acp",
        itemId: "cmd-1",
        itemType: "commandExecution",
        summary: "git status",
        status: "completed",
      },
    ]);

    expect(transcript).toHaveLength(1);
    expect(transcript[0]?.summary).toBe("ran 1 command");
    expect(transcript[0]?.status).toBeNull();
    expect(transcript[0]?.details).toEqual([
      {
        category: "command",
        detailText: null,
        id: "cmd-1",
        label: "command git status",
        status: "completed",
        tone: "muted",
      },
    ]);
  });

  it("counts failed commands as ordinary activity", () => {
    const transcript = toAgentTranscript([
      {
        type: "item-started",
        providerId: "acp",
        itemId: "cmd-1",
        itemType: "commandExecution",
        summary: "git diff --check",
        status: "inProgress",
      },
      {
        type: "item-completed",
        providerId: "acp",
        itemId: "cmd-1",
        itemType: "commandExecution",
        summary: "git diff --check",
        status: "failed",
      },
    ]);

    expect(transcript).toHaveLength(1);
    expect(transcript[0]?.tone).toBe("activity");
    expect(transcript[0]?.status).toBeNull();
    expect(transcript[0]?.summary).toBe("ran 1 command");
  });

  it("keeps failed command output with the failed activity", () => {
    const transcript = toAgentTranscript([
      {
        type: "item-completed",
        providerId: "acp",
        itemId: "cmd-1",
        itemType: "commandExecution",
        summary: "git diff --check",
        text: "src/App.cs: trailing whitespace",
        status: "failed",
      },
    ]);

    expect(transcript[0]?.details[0]).toMatchObject({
      detailText: "src/App.cs: trailing whitespace",
      status: "failed",
      tone: "muted",
    });
  });

  it("keeps a provider category and its output on the step", () => {
    const transcript = toAgentTranscript([
      {
        type: "item-completed",
        providerId: "acp",
        itemId: "execute-1",
        itemType: "tool",
        category: "execute",
        summary: "run tests",
        text: "test output",
        status: "completed",
      },
      {
        type: "item-completed",
        providerId: "acp",
        itemId: "read-1",
        itemType: "tool",
        category: "read",
        summary: "source file",
        text: "file contents",
        status: "completed",
      },
    ]);

    expect(transcript[0]?.details).toMatchObject([
      { category: "execute", detailText: "test output" },
      { category: "read", detailText: "file contents" },
    ]);
  });

  it("shows a failed turn even when no separate error notification arrived", () => {
    const transcript = toAgentTranscript([
      {
        type: "turn-completed",
        providerId: "acp",
        turnId: "turn-1",
        summary: "ACP usage limit reached",
        text: "You have no weighted tokens left",
        status: "failed",
      },
    ]);

    expect(transcript).toHaveLength(1);
    expect(transcript[0]).toMatchObject({
      kind: "notice",
      tone: "error",
      summary: "ACP usage limit reached",
      text: "You have no weighted tokens left",
      status: "failed",
    });
  });

  it("does not duplicate a failed turn that already emitted an error", () => {
    const transcript = toAgentTranscript([
      {
        type: "error",
        providerId: "acp",
        turnId: "turn-1",
        summary: "ACP usage limit reached",
        text: "You have no weighted tokens left",
        status: "failed",
      },
      {
        type: "turn-completed",
        providerId: "acp",
        turnId: "turn-1",
        summary: "ACP usage limit reached",
        text: "You have no weighted tokens left",
        status: "failed",
      },
    ]);

    expect(transcript).toHaveLength(1);
    expect(transcript[0]?.tone).toBe("error");
    expect(transcript[0]?.status).toBe("failed");
  });

  it("shows when a provider warning will retry", () => {
    const transcript = toAgentTranscript([
      {
        type: "warning",
        providerId: "acp",
        turnId: "turn-1",
        summary: "ACP is temporarily overloaded",
        text: "Retrying the request",
        status: "retrying",
      },
    ]);

    expect(transcript).toHaveLength(1);
    expect(transcript[0]).toMatchObject({
      tone: "warning",
      status: "retrying",
    });
  });

  it("shows only the latest running step in the activity summary", () => {
    const transcript = toAgentTranscript([
      {
        type: "item-started",
        providerId: "acp",
        itemId: "cmd-1",
        itemType: "commandExecution",
        summary: "rg -n agent src/web/src",
        status: "inProgress",
      },
      {
        type: "item-started",
        providerId: "acp",
        itemId: "cmd-2",
        itemType: "commandExecution",
        summary: "pnpm verify",
        status: "inProgress",
      },
    ]);

    expect(transcript).toHaveLength(1);
    expect(transcript[0]?.summary).toBe("running command: pnpm verify");
    expect(transcript[0]?.details.map((step) => step.label)).toEqual([
      "command rg -n agent src/web/src",
      "command pnpm verify",
    ]);
  });

  it("compacts patch and diff protocol updates into expandable activity", () => {
    const transcript = toAgentTranscript([
      {
        type: "file-patch-updated",
        providerId: "acp",
        itemId: "patch-1",
        summary: "src/App.cs",
      },
      { type: "turn-diff", providerId: "acp", text: "diff --git a/file b/file" },
    ]);

    expect(transcript).toHaveLength(1);
    expect(transcript[0]?.summary).toBe("edited 1 file");
    expect(transcript[0]?.details.map((step) => [step.label, step.status])).toEqual([
      ["edit src/App.cs", "updated"],
      ["diff ready", "ready"],
    ]);
    expect(transcript[0]?.details[1]?.detailText).toBe("diff --git a/file b/file");
  });

  it("does not count a cancelled edit as an edited file", () => {
    const edit = {
      providerId: "acp",
      turnId: "1",
      itemId: "tool:write",
      category: "edit",
      summary: "Write restart.txt",
    };
    const transcript = toAgentTranscript([
      { type: "item-started", ...edit, status: "running" },
      { type: "item-completed", ...edit, status: "cancelled" },
    ]);

    expect(transcript[0]?.summary).toBe("cancelled 1 step");
  });

  it("collapses multiple edit locations into one expandable edit group", () => {
    const transcript = toAgentTranscript([
      {
        type: "edit-location",
        providerId: "acp",
        itemId: "edit-1",
        text: "src/a.ts:1",
      },
      {
        type: "edit-location",
        providerId: "acp",
        itemId: "edit-2",
        text: "src/b.ts:2",
      },
      {
        type: "edit-location",
        providerId: "acp",
        itemId: "edit-3",
        text: "src/c.ts:3",
      },
    ]);

    expect(transcript).toHaveLength(1);
    expect(transcript[0]?.label).toBe("Edits");
    expect(transcript[0]?.summary).toBe("edited 3 files");
    expect(transcript[0]?.details.map((step) => [step.label, step.actionMessage?.itemId])).toEqual([
      ["src/a.ts:1", "edit-1"],
      ["src/b.ts:2", "edit-2"],
      ["src/c.ts:3", "edit-3"],
    ]);
  });

  it("keeps every assistant update in its own transcript entry", () => {
    const transcript = toAgentTranscript([
      { type: "user-message", providerId: "acp", text: "edit a comment" },
      {
        type: "item-completed",
        providerId: "acp",
        itemId: "msg-1",
        itemType: "agentMessage",
        text: "I'll scan for a low-risk comment.",
        status: "completed",
      },
      {
        type: "item-completed",
        providerId: "acp",
        itemId: "msg-2",
        itemType: "agentMessage",
        text: "I found a safe candidate.",
        status: "completed",
      },
      {
        type: "item-completed",
        providerId: "acp",
        itemId: "msg-3",
        itemType: "agentMessage",
        text: "Edited one comment in src/file.ts.",
        status: "completed",
      },
    ]);

    expect(transcript.map((entry) => [entry.label, entry.text])).toEqual([
      ["You", "edit a comment"],
      ["Agent", "I'll scan for a low-risk comment."],
      ["Agent", "I found a safe candidate."],
      ["Agent", "Edited one comment in src/file.ts."],
    ]);
    expect(new Set(transcript.slice(1).map((entry) => entry.id)).size).toBe(3);
  });

  it("does not collapse final assistant messages across prompts", () => {
    const transcript = toAgentTranscript([
      { type: "user-message", providerId: "acp", text: "first" },
      {
        type: "item-completed",
        providerId: "acp",
        itemId: "msg-1",
        itemType: "agentMessage",
        text: "First result.",
        status: "completed",
      },
      { type: "user-message", providerId: "acp", text: "second" },
      {
        type: "item-completed",
        providerId: "acp",
        itemId: "msg-2",
        itemType: "agentMessage",
        text: "Second result.",
        status: "completed",
      },
    ]);

    expect(transcript.map((entry) => entry.label)).toEqual(["You", "Agent", "You", "Agent"]);
  });

  it("keeps primary and subagent narration with colliding item ids", () => {
    const transcript = toAgentTranscript([
      { type: "user-message", providerId: "acp", threadId: "primary", text: "work" },
      {
        type: "item-completed",
        providerId: "acp",
        threadId: "primary",
        turnId: "turn-1",
        itemId: "message-1",
        itemType: "agentMessage",
        text: "Primary update",
      },
      {
        type: "item-completed",
        providerId: "acp",
        threadId: "subagent",
        turnId: "turn-1",
        itemId: "message-1",
        itemType: "agentMessage",
        text: "Subagent update",
      },
    ]);

    expect(transcript[1]?.text).toBe("Primary update");
    expect(transcript[2]?.text).toBe("Subagent update");
    expect(transcript[1]?.id).not.toBe(transcript[2]?.id);
  });

  it("scopes request resolution and reported errors to their originating thread", () => {
    const transcript = toAgentTranscript([
      {
        type: "approval-requested",
        providerId: "acp",
        threadId: "root",
        turnId: "same-turn",
        itemId: "same-item",
        status: "pending",
      },
      {
        type: "approval-requested",
        providerId: "acp",
        threadId: "sub",
        turnId: "same-turn",
        itemId: "same-item",
        status: "pending",
      },
      {
        type: "approval-resolved",
        providerId: "acp",
        threadId: "sub",
        turnId: "same-turn",
        itemId: "same-item",
        status: "accept",
      },
      {
        type: "error",
        providerId: "acp",
        threadId: "sub",
        turnId: "same-turn",
        text: "Subagent failed",
      },
      {
        type: "turn-completed",
        providerId: "acp",
        threadId: "root",
        turnId: "same-turn",
        status: "failed",
        text: "Root failed",
      },
    ]);

    const requests = transcript.filter((entry) => entry.kind === "request");
    expect(requests.map((entry) => entry.status)).toEqual(["accepted", "pending"]);
    expect(transcript.filter((entry) => entry.tone === "error").map((entry) => entry.text)).toEqual(
      ["Subagent failed", "Root failed"],
    );
  });

  it("keeps work before the later permission and result", () => {
    const transcript = toAgentTranscript([
      {
        type: "item-completed",
        providerId: "acp",
        itemId: "cmd-1",
        itemType: "commandExecution",
        summary: "git status",
        status: "completed",
      },
      {
        type: "approval-requested",
        providerId: "acp",
        itemId: "approval-1",
        summary: "Run tests?",
        status: "pending",
      },
      { type: "approval-resolved", providerId: "acp", itemId: "approval-1", status: "accept" },
      {
        type: "item-completed",
        providerId: "acp",
        itemId: "msg-1",
        itemType: "agentMessage",
        text: "Done.",
        status: "completed",
      },
    ]);

    expect(transcript.map((entry) => entry.label)).toEqual(["Working", "Permission", "Agent"]);
  });

  it("keeps work in one group below its latest note until the user speaks or the turn ends", () => {
    const note = (itemId: string): AgentPaneUpdate => ({
      type: "item-completed",
      providerId: "acp",
      turnId: "turn",
      itemId,
      itemType: "agentMessage",
      text: itemId,
    });
    const command = (itemId: string): AgentPaneUpdate => ({
      type: "item-completed",
      providerId: "acp",
      turnId: "turn",
      itemId,
      itemType: "commandExecution",
      summary: itemId,
      status: "completed",
    });
    const transcript = toAgentTranscript([
      { type: "user-message", providerId: "acp", turnId: "turn", text: "Build it" },
      note("Answer"),
      command("read"),
      note("Building"),
      command("build"),
      command("test"),
      { ...note("Stopped"), final: true },
      command("publish"),
      note("Done"),
      { type: "turn-completed", providerId: "acp", turnId: "turn", status: "end_turn" },
      command("late"),
      { type: "user-steer", providerId: "acp", turnId: "turn", text: "Also lint" },
      command("lint"),
    ]);

    expect(transcript.map((entry) => entry.text ?? entry.summary)).toEqual([
      "Build it",
      "Answer",
      "Building",
      "Stopped",
      "ran 4 commands",
      "Done",
      "ran 1 command",
      "Also lint",
      "ran 1 command",
    ]);
  });

  it("keeps work on both sides of a resolved permission in one group below it", () => {
    const transcript = toAgentTranscript([
      {
        type: "item-completed",
        providerId: "acp",
        itemId: "cmd-1",
        itemType: "commandExecution",
        summary: "git status",
        status: "completed",
      },
      {
        type: "approval-requested",
        providerId: "acp",
        itemId: "approval-1",
        summary: "Run tests?",
        status: "pending",
      },
      { type: "approval-resolved", providerId: "acp", itemId: "approval-1", status: "accept" },
      {
        type: "item-started",
        providerId: "acp",
        itemId: "cmd-2",
        itemType: "commandExecution",
        summary: "pnpm test",
        status: "inProgress",
      },
    ]);

    expect(transcript.map((entry) => entry.label)).toEqual(["Permission", "Working"]);
    expect(transcript[1]!.detailCount).toBe(2);
  });

  it("keeps a pending request below the working block so the ask stays at the bottom", () => {
    const transcript = toAgentTranscript([
      {
        type: "item-completed",
        providerId: "acp",
        itemId: "cmd-1",
        itemType: "commandExecution",
        summary: "git status",
        status: "completed",
      },
      {
        type: "approval-requested",
        providerId: "acp",
        itemId: "approval-1",
        summary: "Run tests?",
        status: "pending",
      },
    ]);

    expect(transcript.map((entry) => [entry.label, entry.status])).toEqual([
      ["Working", null],
      ["Permission", "pending"],
    ]);
  });

  it("coalesces assistant deltas and replaces them with the completed item", () => {
    const streamed: AgentPaneUpdate[] = [
      { type: "user-message", providerId: "acp", turnId: "turn-1", text: "hello" },
      {
        type: "agent-message-delta",
        providerId: "acp",
        turnId: "turn-1",
        itemId: "message-1",
        itemType: "agentMessage",
        text: "Hel",
      },
      {
        type: "agent-message-delta",
        providerId: "acp",
        turnId: "turn-1",
        itemId: "message-1",
        itemType: "agentMessage",
        text: "lo",
      },
    ];
    const provisional = toAgentTranscript(streamed);

    expect(provisional.map((entry) => [entry.text, entry.streaming])).toEqual([
      ["hello", false],
      ["Hello", true],
    ]);

    const completed = toAgentTranscript([
      ...streamed,
      {
        type: "item-completed",
        providerId: "acp",
        turnId: "turn-1",
        itemId: "message-1",
        itemType: "agentMessage",
        text: "Hello!",
        status: "completed",
      },
    ]);

    expect(completed.map((entry) => [entry.text, entry.streaming])).toEqual([
      ["hello", false],
      ["Hello!", false],
    ]);
  });

  it("coalesces thought deltas into one visible Thinking entry", () => {
    const transcript = toAgentTranscript([
      {
        type: "thought-message-delta",
        providerId: "acp",
        turnId: "turn-1",
        itemId: "thought-1",
        itemType: "thought",
        text: "Inspect",
      },
      {
        type: "thought-message-delta",
        providerId: "acp",
        turnId: "turn-1",
        itemId: "thought-1",
        itemType: "thought",
        text: " code",
      },
    ]);

    expect(transcript).toHaveLength(1);
    expect(transcript[0]).toMatchObject({
      kind: "thought",
      label: "Thinking",
      text: "Inspect code",
      streaming: true,
      details: [],
    });
  });

  it("promotes a completed plan into an openable result while its delta stays provisional activity", () => {
    const provisional = toAgentTranscript([
      {
        type: "plan-delta",
        providerId: "acp",
        threadId: "thread-1",
        turnId: "turn-1",
        itemId: "plan-1",
        itemType: "plan",
        text: "# Draft plan",
      },
    ]);
    expect(provisional).toMatchObject([{ kind: "activity", label: "Working" }]);

    const completed = toAgentTranscript([
      {
        type: "plan-delta",
        providerId: "acp",
        threadId: "thread-1",
        turnId: "turn-1",
        itemId: "plan-1",
        itemType: "plan",
        text: "# Draft plan",
      },
      {
        type: "item-completed",
        providerId: "acp",
        threadId: "thread-1",
        turnId: "turn-1",
        itemId: "plan-1",
        itemType: "plan",
        text: "# Final plan",
        status: "completed",
      },
    ]);

    expect(completed).toHaveLength(1);
    expect(completed[0]).toMatchObject({
      kind: "plan",
      label: "Plan",
      summary: "Ready to review in the editor",
      text: null,
      tone: "assistant",
    });
    expect(completed[0]?.actionMessage).toMatchObject({
      itemId: "plan-1",
      threadId: "thread-1",
      turnId: "turn-1",
    });

    const unavailable = toAgentTranscript([
      {
        type: "item-completed",
        providerId: "acp",
        threadId: "thread-1",
        turnId: "turn-1",
        itemId: "plan-2",
        itemType: "plan",
        text: " ",
      },
    ]);
    expect(unavailable[0]).toMatchObject({ summary: "Plan is unavailable", actionMessage: null });
  });

  it("keeps an ACP task-list update in activity instead of promoting it to a plan", () => {
    const transcript = toAgentTranscript([
      {
        type: "item-completed",
        providerId: "acp",
        threadId: "thread-1",
        turnId: "turn-1",
        itemId: "progress:current",
        itemType: "progress",
        category: "progress",
        summary: "Task list",
        text: "- [x] Inspect\n- [~] Implement",
        status: "updated",
      },
    ]);

    expect(transcript).toHaveLength(1);
    expect(transcript[0]).toMatchObject({ kind: "activity", actionMessage: null });
    expect(transcript[0]?.details).toMatchObject([
      { category: "progress", detailText: "- [x] Inspect\n- [~] Implement" },
    ]);
  });

  it("assigns a unique id to every entry and nested step (the reconcile key precondition)", () => {
    const transcript = toAgentTranscript([
      { type: "user-message", providerId: "acp", turnId: "t1", itemId: "u1", text: "q1" },
      {
        type: "item-completed",
        providerId: "acp",
        turnId: "t1",
        itemId: "cmd1",
        itemType: "commandExecution",
        summary: "git status",
        status: "completed",
      },
      {
        type: "item-completed",
        providerId: "acp",
        turnId: "t1",
        itemId: "cmd2",
        itemType: "commandExecution",
        summary: "npm test",
        status: "completed",
      },
      {
        type: "item-completed",
        providerId: "acp",
        turnId: "t1",
        itemId: "a1",
        itemType: "agentMessage",
        text: "answer one",
        status: "completed",
      },
      { type: "turn-completed", providerId: "acp", turnId: "t1", status: "completed" },
      // A message with no itemId must still get a unique id, not collide on "".
      { type: "warning", providerId: "acp", turnId: "t1", summary: "heads up" },
      { type: "user-message", providerId: "acp", turnId: "t2", itemId: "u2", text: "q2" },
      {
        type: "item-started",
        providerId: "acp",
        turnId: "t2",
        itemId: "cmd3",
        itemType: "commandExecution",
        summary: "ls",
        status: "inProgress",
      },
    ]);

    const ids = [
      ...transcript.map((entry) => entry.id),
      ...transcript.flatMap((entry) => entry.details.map((step) => step.id)),
    ];
    expect(ids).not.toContain("");
    expect(new Set(ids).size).toBe(ids.length);
  });

  it("keeps a durable entry's id stable as later messages arrive", () => {
    const prefix: AgentPaneUpdate[] = [
      { type: "user-message", providerId: "acp", turnId: "t1", itemId: "u1", text: "q1" },
      {
        type: "item-completed",
        providerId: "acp",
        turnId: "t1",
        itemId: "a1",
        itemType: "agentMessage",
        text: "answer one",
        status: "completed",
      },
    ];
    const before = toAgentTranscript(prefix);
    const assistantId = before.find((entry) => entry.tone === "assistant")?.id;
    expect(assistantId).toBeDefined();

    const after = toAgentTranscript([
      ...prefix,
      { type: "user-message", providerId: "acp", turnId: "t2", itemId: "u2", text: "q2" },
    ]);
    expect(after.find((entry) => entry.id === assistantId)?.text).toBe("answer one");
  });

  describe("a workflow run's rail", () => {
    const run = (state = "running", prompt = "") =>
      ({
        type: "workflow-run",
        providerId: "acp",
        itemId: "run:r-1",
        run: {
          id: "r-1",
          workflow: "basic-task",
          state,
          startedAtMs: 0,
          endedAtMs: null,
          prompt,
          images: [],
        },
      }) as AgentPaneUpdate;
    const visit = (id: number, stage: string, ownConversation = false, state = "running") =>
      ({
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
          state,
          summary: "",
          reason: "",
          role: null,
          ownConversation,
          startedAtMs: 0,
          endedAtMs: null,
          attempts: 0,
        },
      }) as AgentPaneUpdate;
    const kickoff = (turnId: string, visitId: number, purpose = "stage") =>
      ({
        type: "user-message",
        providerId: "acp",
        turnId,
        itemId: `u${turnId}`,
        text: `do stage ${visitId}`,
        origin: { kind: "workflow", run: "r-1", visit: visitId, purpose },
      }) as AgentPaneUpdate;
    const reply = (turnId: string, text: string) => ({
      type: "item-completed",
      providerId: "acp",
      turnId,
      itemId: `a${turnId}-${text}`,
      itemType: "agentMessage",
      text,
      final: true,
    });
    const done = (turnId: string) => ({
      type: "turn-completed",
      providerId: "acp",
      turnId,
      status: "end_turn",
    });

    it("shows a stage's row where its own turn starts, and never the turn's prompt", () => {
      const entries = toAgentTranscript([
        kickoff("1", 1),
        run("running", "fix it"),
        visit(1, "change"),
        reply("1", "changed it"),
        done("1"),
      ]);

      expect(entries.map((entry) => [entry.kind, entry.label, entry.text, entry.visit])).toEqual([
        ["message", "You", "fix it", undefined],
        ["run", "basic-task", null, undefined],
        ["stage", "change", null, undefined],
        ["message", "Agent", "changed it", "r-1/1"],
      ]);
      expect(entries[2]!.workflowVisit).toMatchObject({ stage: "change", state: "running" });
    });

    it("draws the run prompt's images on its prompt row, not in the stage's turn", () => {
      const image = {
        type: "user-image",
        providerId: "acp",
        turnId: "1",
        itemId: "img-1",
        mediaType: "image/png",
        mediaData: "AAAA",
      } as AgentPaneUpdate;
      const withImage = {
        ...run("running"),
        run: { ...run("running").run!, images: ["/docs/prompt/r-1/image-1.png"] },
      } as AgentPaneUpdate;
      const entries = toAgentTranscript([
        kickoff("1", 1),
        image,
        withImage,
        visit(1, "change"),
        reply("1", "changed it"),
        done("1"),
      ]);

      expect(entries.map((entry) => [entry.kind, entry.label, entry.visit])).toEqual([
        ["message", "Image", undefined],
        ["run", "basic-task", undefined],
        ["stage", "change", undefined],
        ["message", "Agent", "r-1/1"],
      ]);
      expect(entries[0]!.actionMessage).toBe(image);
    });

    it("gives a stage the turns up to the next stage's and counts what the user said there", () => {
      const entries = toAgentTranscript([
        run(),
        visit(1, "change"),
        kickoff("1", 1),
        reply("1", "changed it"),
        done("1"),
        {
          type: "user-message",
          providerId: "acp",
          turnId: "2",
          itemId: "u2",
          text: "skip the docs",
        },
        { type: "user-steer", providerId: "acp", turnId: "2", itemId: "s2", text: "and the nit" },
        reply("2", "noted"),
        done("2"),
        visit(2, "address"),
        kickoff("3", 2),
        reply("3", "addressed"),
        done("3"),
      ]);

      expect(
        entries.map((entry) => [entry.kind === "message" ? entry.text : entry.kind, entry.visit]),
      ).toEqual([
        ["run", undefined],
        ["stage", undefined],
        ["changed it", "r-1/1"],
        ["skip the docs", "r-1/1"],
        ["and the nit", "r-1/1"],
        ["noted", "r-1/1"],
        ["stage", undefined],
        ["addressed", "r-1/2"],
      ]);
      expect(
        entries.filter((entry) => entry.kind === "stage").map((entry) => entry.fromYou),
      ).toEqual([2, 0]);
    });

    it("ends a stage's span when a stage starts elsewhere, once the turn under way completes", () => {
      const entries = toAgentTranscript([
        run(),
        visit(1, "change"),
        kickoff("1", 1),
        visit(2, "review", true),
        reply("1", "closing words"),
        done("1"),
        {
          type: "user-message",
          providerId: "acp",
          turnId: "2",
          itemId: "u2",
          text: "while it reviews",
        },
        reply("2", "answer"),
      ]);

      expect(
        entries.map((entry) => [entry.kind === "message" ? entry.text : entry.kind, entry.visit]),
      ).toEqual([
        ["run", undefined],
        ["stage", undefined],
        ["closing words", "r-1/1"],
        ["stage", undefined],
        ["while it reviews", undefined],
        ["answer", undefined],
      ]);
    });

    it("gives a row in no turn, like the agent's process failing, to the stage whose span it falls in", () => {
      const failure = (itemId: string) => ({
        type: "error",
        providerId: "acp",
        itemId,
        text: "ACP agent closed stdout while it was still running.",
      });
      const entries = toAgentTranscript([
        run(),
        visit(1, "change"),
        kickoff("1", 1),
        reply("1", "changing"),
        done("1"),
        failure("e1"),
        visit(2, "ship"),
        kickoff("2", 2, "summary"),
        failure("e2"),
      ]);

      expect(entries.filter((entry) => entry.tone === "error").map((entry) => entry.visit)).toEqual(
        ["r-1/1", undefined],
      );
    });

    describe("owns rows by where they fall in the journal", () => {
      const owners = (messages: unknown[]) =>
        projectAgentTranscript(messages as AgentPaneUpdate[], new Map(), false)
          .entries.filter((entry) => entry.kind !== "stage" && entry.kind !== "run")
          .map((entry) => [
            entry.kind === "activity" ? "work" : (entry.text ?? entry.kind),
            entry.visit,
          ]);
      const tool = (turnId: string, itemId: string, type = "item-completed") => ({
        type,
        providerId: "acp",
        turnId,
        itemId,
        itemType: "tool",
        category: "execute",
        summary: "ls",
        status: type === "item-completed" ? "completed" : "inProgress",
      });

      it("keeps the error a turn's end reports in the stage that turn belonged to", () => {
        expect(
          owners([
            run(),
            visit(1, "change"),
            kickoff("1", 1),
            visit(2, "ship"),
            {
              type: "turn-completed",
              providerId: "acp",
              turnId: "1",
              status: "failed",
              text: "agent crashed",
            },
            { type: "user-message", providerId: "acp", turnId: "2", itemId: "u2", text: "later" },
          ]),
        ).toEqual([
          ["agent crashed", "r-1/1"],
          ["later", undefined],
        ]);
      });

      it("keeps a tool that completes after the stage moved on in the stage it started in", () => {
        expect(
          owners([
            run(),
            visit(1, "change"),
            kickoff("1", 1),
            tool("1", "t1", "item-started"),
            done("1"),
            visit(2, "ship"),
            kickoff("2", 2),
            tool("1", "t1"),
            tool("2", "t2"),
          ]),
        ).toEqual([
          ["work", "r-1/1"],
          ["work", "r-1/2"],
        ]);
      });

      it("puts a BTW card and a dashboard card asked inside a stage in that stage", () => {
        const card = (kind: "aside" | "dashboard") => ({
          id: kind,
          kind,
          label: kind,
          tone: "system" as const,
          actionMessage: null,
          detailCount: 0,
          details: [],
          status: null,
          streaming: false,
          summary: null,
          text: kind,
        });
        const btw = { type: "side-conversation-started", providerId: "acp", conversationId: "b" };
        const board = { type: "item-completed", providerId: "acp", turnId: "1", itemId: "d" };
        const messages = [
          run(),
          visit(1, "change"),
          kickoff("1", 1),
          btw,
          board,
        ] as AgentPaneUpdate[];
        const cards = new Map([
          [messages[3]!, card("aside")],
          [messages[4]!, card("dashboard")],
        ]);
        expect(
          projectAgentTranscript(messages, cards, false)
            .entries.filter((entry) => entry.kind === "aside" || entry.kind === "dashboard")
            .map((entry) => [entry.kind, entry.visit]),
        ).toEqual([
          ["aside", "r-1/1"],
          ["dashboard", "r-1/1"],
        ]);
      });

      it("puts a BTW card asked between two stages in the one that starts next", () => {
        const btw = { type: "side-conversation-started", providerId: "acp", conversationId: "b" };
        const early = { ...btw, conversationId: "a" };
        const messages = [
          early,
          run(),
          visit(1, "change"),
          kickoff("1", 1),
          { type: "turn-completed", providerId: "acp", turnId: "1" },
          { type: "turn-started", providerId: "acp", turnId: "2" },
          visit(2, "review"),
          { type: "turn-completed", providerId: "acp", turnId: "2" },
          btw,
          kickoff("3", 2),
        ] as AgentPaneUpdate[];
        const card = (id: string) => ({
          id,
          kind: "aside" as const,
          label: id,
          tone: "system" as const,
          actionMessage: null,
          detailCount: 0,
          details: [],
          status: null,
          streaming: false,
          summary: null,
          text: id,
        });
        const cards = new Map([
          [messages[0]!, card("before the run")],
          [messages[8]!, card("between")],
        ]);
        expect(
          projectAgentTranscript(messages, cards, false)
            .entries.filter((entry) => entry.kind === "aside")
            .map((entry) => [entry.id, entry.visit]),
        ).toEqual([
          ["before the run", undefined],
          ["between", "r-1/2"],
        ]);
      });

      it("puts a BTW card asked while a stage works in its own conversation in that stage, which the ledger's one row shows as done", () => {
        const btw = { type: "side-conversation-started", providerId: "acp", conversationId: "b" };
        const messages = [
          run(),
          visit(1, "review", true, "done"),
          btw,
          visit(2, "address"),
          kickoff("1", 2),
        ] as AgentPaneUpdate[];
        const cards = new Map([
          [
            messages[2]!,
            {
              id: "btw",
              kind: "aside" as const,
              label: "btw",
              tone: "system" as const,
              actionMessage: null,
              detailCount: 0,
              details: [],
              status: null,
              streaming: false,
              summary: null,
              text: "btw",
            },
          ],
        ]);
        expect(
          projectAgentTranscript(messages, cards, false).entries.find(
            (entry) => entry.kind === "aside",
          )?.visit,
        ).toBe("r-1/1");
      });

      it("keeps a group of edits in its stage, and never groups edits across two stages", () => {
        const edit = (turnId: string, itemId: string) => ({
          type: "edit-location",
          providerId: "acp",
          turnId,
          itemId,
          text: `${itemId}.ts:1`,
        });
        const entries = projectAgentTranscript(
          [
            run(),
            visit(1, "change"),
            kickoff("1", 1),
            edit("1", "a"),
            edit("1", "b"),
            done("1"),
            visit(2, "ship"),
            kickoff("2", 2),
            edit("2", "c"),
            edit("2", "d"),
          ] as AgentPaneUpdate[],
          new Map(),
          false,
        ).entries.filter((entry) => entry.label === "Edits");
        expect(entries.map((entry) => [entry.summary, entry.visit])).toEqual([
          ["edited 2 files", "r-1/1"],
          ["edited 2 files", "r-1/2"],
        ]);
      });

      it("gives a question about a stage that works elsewhere only its own turn here", () => {
        expect(
          owners([
            run(),
            visit(1, "review", true, "asking"),
            kickoff("1", 1, "question"),
            reply("1", "Review it?"),
            done("1"),
            {
              type: "user-message",
              providerId: "acp",
              turnId: "2",
              itemId: "u2",
              text: "meanwhile",
            },
          ]),
        ).toEqual([
          ["Review it?", "r-1/1"],
          ["meanwhile", undefined],
        ]);
      });
    });

    it("ends a stage's span when a stage is reached that has no turn here, like one its if skips", () => {
      const entries = toAgentTranscript([
        run(),
        visit(1, "change"),
        kickoff("1", 1),
        reply("1", "changed it"),
        visit(2, "polish", false, "deciding"),
        done("1"),
        { type: "user-message", providerId: "acp", turnId: "2", itemId: "u2", text: "no polish" },
        reply("2", "answered"),
      ]);

      expect(
        entries
          .filter((entry) => entry.kind === "message")
          .map((entry) => [entry.text, entry.visit]),
      ).toEqual([
        ["changed it", "r-1/1"],
        ["no polish", undefined],
        ["answered", undefined],
      ]);
    });

    it("ends a stage's span where its run ends, with no closing turn", () => {
      const end = { ...run("cancelled"), type: "workflow-run-end", itemId: "run:r-1:end" };
      const later = (turnId: string, text: string) => ({
        type: "user-message",
        providerId: "acp",
        turnId,
        itemId: `u${turnId}`,
        text,
      });
      const idle = toAgentTranscript([
        run("cancelled"),
        visit(1, "change", false, "cancelled"),
        kickoff("1", 1),
        reply("1", "changing"),
        done("1"),
        end,
        later("2", "unrelated later question"),
      ]);
      const midTurn = toAgentTranscript([
        run("done"),
        visit(1, "change", false, "done"),
        kickoff("1", 1),
        end,
        reply("1", "finished it"),
        done("1"),
        later("2", "unrelated later question"),
      ]);

      // The ended run folds its stage, so only the later turn is drawn, and it belongs to no stage.
      for (const entries of [idle, midTurn]) {
        expect(
          entries
            .filter((entry) => entry.kind === "message")
            .map((entry) => [entry.text, entry.visit]),
        ).toEqual([["unrelated later question", undefined]]);
        expect(entries.find((entry) => entry.kind === "stage")!.fromYou).toBe(0);
      }
    });

    it("gives a turn to the stage its own prompt names, though the turn's start row comes first", () => {
      const started = (turnId: string) => ({ type: "turn-started", providerId: "acp", turnId });
      const entries = toAgentTranscript([
        run(),
        visit(1, "review"),
        started("1"),
        kickoff("1", 1),
        reply("1", "first pass"),
        done("1"),
        visit(3, "review"),
        started("2"),
        kickoff("2", 3),
        reply("2", "second pass"),
        done("2"),
        started("3"),
        kickoff("3", 0, "summary"),
        reply("3", "summary"),
      ]);

      expect(
        entries
          .filter((entry) => entry.kind === "message")
          .map((entry) => [entry.text, entry.visit]),
      ).toEqual([
        ["first pass", "r-1/1"],
        ["second pass", "r-1/3"],
        ["summary", undefined],
      ]);
    });

    it("keeps a question in its stage and gives the summary to no stage", () => {
      const entries = toAgentTranscript([
        run(),
        visit(1, "plan"),
        kickoff("1", 1),
        reply("1", "planned"),
        done("1"),
        kickoff("2", 1, "question"),
        reply("2", "Approve the plan?"),
        done("2"),
        kickoff("3", 0, "summary"),
        reply("3", "Here is what changed"),
      ]);

      expect(
        entries
          .filter((entry) => entry.kind === "message")
          .map((entry) => [entry.text, entry.visit]),
      ).toEqual([
        ["planned", "r-1/1"],
        ["Approve the plan?", "r-1/1"],
        ["Here is what changed", undefined],
      ]);
    });

    describe("a question asked in the reply that completes a stage", () => {
      const question = (visitId: number) =>
        ({
          type: "workflow-question",
          providerId: "acp",
          itemId: `question:r-1/${visitId}`,
          origin: { kind: "workflow", run: "r-1", visit: visitId, purpose: "question" },
        }) as AgentPaneUpdate;
      const rows = (messages: AgentPaneUpdate[]) =>
        projectAgentTranscript(messages, new Map(), false)
          .entries.filter((entry) => entry.kind !== "run")
          .map((entry) => [entry.text ?? entry.label, entry.visit, entry.asked]);
      const answer = { type: "user-message", providerId: "acp", turnId: "2", itemId: "u2" };

      it("is the asked group's from there on, with the user's reply", () => {
        expect(
          rows([
            run(),
            visit(1, "proposals", false, "asking"),
            visit(2, "propose", false, "done"),
            kickoff("1", 2),
            reply("1", "proposed it"),
            question(1),
            reply("1", "Approve it?"),
            done("1"),
            { ...answer, text: "why?" },
            reply("2", "because"),
          ]),
        ).toEqual([
          ["proposals", undefined, undefined],
          ["propose", undefined, undefined],
          ["proposed it", "r-1/2", undefined],
          ["Approve it?", "r-1/1", true],
          ["why?", "r-1/1", undefined],
          ["because", "r-1/1", undefined],
        ]);
      });

      it("reaches a later stage at once when it is that stage's if", () => {
        expect(
          rows([
            run(),
            visit(1, "change", false, "done"),
            kickoff("1", 1),
            reply("1", "changed it"),
            visit(2, "polish", false, "asking"),
            question(2),
            reply("1", "Polish it?"),
            done("1"),
          ]),
        ).toEqual([
          ["change", undefined, undefined],
          ["changed it", "r-1/1", undefined],
          ["polish", undefined, undefined],
          ["Polish it?", "r-1/2", true],
        ]);
      });

      it("keeps the edits made while asking with the question", () => {
        const edit = (itemId: string) => ({
          type: "edit-location",
          providerId: "acp",
          turnId: "1",
          itemId,
          text: `${itemId}.ts:1`,
        });
        expect(
          rows([
            run(),
            visit(1, "proposals", false, "asking"),
            visit(2, "propose", false, "done"),
            kickoff("1", 2),
            question(1),
            edit("a"),
            edit("b"),
            done("1"),
          ]).at(-1),
        ).toEqual(["Edits", "r-1/1", true]);
      });
    });

    it("counts the findings pinned during a stage on its row", () => {
      const finding = (id: string) => ({
        type: "item-completed",
        providerId: "acp",
        turnId: "1",
        itemId: `tool:${id}`,
        itemType: "block",
        category: "finding",
        blockId: id,
      });
      const entries = toAgentTranscript([
        run(),
        visit(1, "change"),
        kickoff("1", 1),
        finding("a"),
        finding("b"),
        done("1"),
      ]);

      expect(entries.find((entry) => entry.kind === "stage")!.findingCount).toBe(2);
      expect(entries.find((entry) => entry.kind === "findings")!.visit).toBe("r-1/1");
    });
  });
});
