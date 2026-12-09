import { beforeEach, describe, expect, it, vi } from "vitest";
import type { ClientSession } from "../bridge";

const bridge = vi.hoisted(() => ({
  invokeCommand: vi.fn(),
  request: vi.fn(),
  installers: new Set<(session: ClientSession) => undefined | (() => void)>(),
  sessions: new Map<
    string,
    {
      client: ClientSession;
      dispose: () => void;
      handlers: Map<string, (payload: Record<string, unknown>) => void>;
    }
  >(),
  nextIncarnation: 0,
  posted: [] as Array<{
    backendId: string;
    slot: string;
    feature: string;
    name: string;
    payload: Record<string, unknown>;
  }>,
}));

const drafts = new Map<string, string>();
vi.stubGlobal("window", {
  sessionStorage: {
    getItem: (key: string) => drafts.get(key) ?? null,
    setItem: (key: string, value: string) => drafts.set(key, value),
    removeItem: (key: string) => drafts.delete(key),
  },
});

vi.mock("../bridge", () => ({
  invokeCommandInSession: bridge.invokeCommand,
  registerSessionFeature: (installer: (session: ClientSession) => undefined | (() => void)) => {
    bridge.installers.add(installer);
    return () => {};
  },
}));

const learning = vi.hoisted(() => ({ record: vi.fn() }));
vi.mock("../commands/usage-store", () => ({
  captureCommandUsage: (backend: string, id: string, query: string) => () =>
    learning.record(backend, id, query),
  slashUsageId: (_session: ClientSession, entry: { kind: string; name: string }) =>
    `${entry.kind}:${entry.name}`,
}));

const store = await import("./composer-store");

function ensureSession(
  backendId: string,
  slot: string,
): {
  client: ClientSession;
  dispose: () => void;
  handlers: Map<string, (payload: Record<string, unknown>) => void>;
} {
  const key = `${backendId}\u0000${slot}`;
  const existing = bridge.sessions.get(key);
  if (existing !== undefined) {
    return existing;
  }
  const handlers = new Map<string, (payload: Record<string, unknown>) => void>();
  const client = {
    closed: false,
    connection: {
      id: backendId,
      onHello: (callback: () => void) => {
        callback();
        return () => {};
      },
    },
    address: { slot, incarnation: `${slot}-incarnation-${++bridge.nextIncarnation}` },
    feature: (feature: string) => ({
      request: bridge.request,
      on: (name: string, handler: (payload: Record<string, unknown>) => void) => {
        handlers.set(`${feature}.${name}`, handler);
        return () => handlers.delete(`${feature}.${name}`);
      },
      publish: (name: string, payload: Record<string, unknown>) => {
        bridge.posted.push({ backendId, slot, feature, name, payload });
      },
    }),
  } as unknown as ClientSession;
  const disposers: Array<() => void> = [];
  const session = {
    client,
    handlers,
    dispose: () => {
      for (const dispose of disposers) dispose();
    },
  };
  bridge.sessions.set(key, session);
  for (const install of bridge.installers) {
    const dispose = install(client);
    if (dispose !== undefined) disposers.push(dispose);
  }
  return session;
}

function deliver(
  backendId: string,
  slot: string,
  name: string,
  payload: Record<string, unknown>,
): void {
  ensureSession(backendId, slot).handlers.get(`agent.${name}`)?.(payload);
}

const owner = (backendId: string, slot: string): ClientSession =>
  ensureSession(backendId, slot).client;

describe("agent composer attachments", () => {
  beforeEach(() => {
    bridge.posted.length = 0;
    drafts.clear();
    bridge.invokeCommand.mockReset();
    bridge.request.mockReset();
  });

  it("captures the backend and blocks submission until the remote upload is ready", async () => {
    const event = pasteEvent(new Blob([new Uint8Array([1, 2, 3])], { type: "image/png" }));
    const session = owner("remote-a", "slot-a");
    store.setComposerDraft(session, "describe it");

    expect(store.captureAgentImagePaste(event, session)).toBe(true);
    expect(store.submitAgentTurn(session, null)).toBe(false);
    await flushAsyncWork();

    const upload = bridge.posted.find(({ name }) => name === "uploadAttachment");
    expect(upload?.backendId).toBe("remote-a");
    expect(upload?.slot).toBe("slot-a");
    const attachmentId = upload?.payload.id as string;

    deliver("remote-a", "slot-a", "attachmentState", {
      id: attachmentId,
      status: "ready",
      error: "",
    });
    expect(store.submitAgentTurn(session, null)).toBe(true);

    const submission = bridge.posted.find(({ name }) => name === "submit");
    expect(submission).toMatchObject({
      backendId: "remote-a",
      slot: "slot-a",
      payload: {
        prompt: "describe it",
        kind: "prompt",
        commandName: "",
        attachmentIds: [attachmentId],
      },
    });
  });

  it("preserves MCP prompt identity and waits for attached images", async () => {
    const session = owner("mcp-prompt", "slot-prompt");
    const invocation = { kind: "mcpPrompt" as const, name: "report-weavie-bug" };
    store.setComposerDraft(session, "/report-weavie-bug invented example");
    store.captureAgentImagePaste(
      pasteEvent(new Blob([new Uint8Array([1])], { type: "image/png" })),
      session,
    );
    expect(store.submitAgentTurn(session, invocation)).toBe(false);
    await flushAsyncWork();
    const attachmentId = bridge.posted.find(({ name }) => name === "uploadAttachment")!.payload.id;
    deliver("mcp-prompt", "slot-prompt", "attachmentState", {
      id: attachmentId,
      status: "ready",
      error: "",
    });
    expect(store.submitAgentTurn(session, invocation)).toBe(true);
    expect(bridge.posted.find(({ name }) => name === "submit")?.payload).toMatchObject({
      prompt: "/report-weavie-bug invented example",
      kind: "mcpPrompt",
      commandName: "report-weavie-bug",
      attachmentIds: [attachmentId],
    });
  });

  it("submits selections as text with no upload and clears their chips on the receipt", () => {
    const session = owner("selection", "slot-selection");
    store.attachAgentSelection(session, { label: "p95 · 14:18", text: "time,now\n14:18,318" });
    expect(store.composerState(session).attachments).toMatchObject([
      { kind: "selection", label: "p95 · 14:18", status: "ready" },
    ]);
    expect(bridge.posted.some(({ name }) => name === "uploadAttachment")).toBe(false);

    expect(store.submitAgentTurn(session, null)).toBe(true);
    const submission = bridge.posted.find(({ name }) => name === "submit")!;
    const selectionId = store.composerState(session).attachments[0]!.id;
    expect(submission.payload).toMatchObject({
      prompt: "",
      attachmentIds: [],
      selections: [{ id: selectionId, label: "p95 · 14:18", text: "time,now\n14:18,318" }],
    });
    deliver("selection", "slot-selection", "submissionState", {
      id: submission.payload.id,
      attachmentIds: [selectionId],
      status: "accepted",
      error: "",
    });
    expect(store.composerState(session).attachments).toEqual([]);
  });

  it("sends a commented selection as its own prompt without touching the composer", () => {
    const session = owner("selection-send", "slot");
    store.setComposerDraft(session, "unrelated draft");
    store.attachAgentSelection(session, { label: "collected", text: "kept" });
    store.sendAgentSelection(session, { label: "notes.txt:1:1-1:6", text: "plain" }, "why?", null);
    const submission = bridge.posted.find(({ name }) => name === "submit")!;
    expect(submission.payload).toMatchObject({
      prompt: "why?",
      kind: "prompt",
      attachmentIds: [],
      selections: [{ label: "notes.txt:1:1-1:6", text: "plain" }],
    });
    deliver("selection-send", "slot", "submissionState", {
      id: submission.payload.id,
      attachmentIds: [],
      status: "accepted",
      error: "",
    });
    expect(store.composerState(session)).toMatchObject({
      draft: "unrelated draft",
      attachments: [{ label: "collected" }],
      pendingSubmission: null,
      error: null,
    });
  });

  it("returns a refused selection send to the composer with its comment and the reason", () => {
    const session = owner("selection-refused", "slot");
    store.sendAgentSelection(session, { label: "notes.txt:1:1-1:6", text: "plain" }, "why?", null);
    deliver("selection-refused", "slot", "submissionState", {
      id: bridge.posted.find(({ name }) => name === "submit")!.payload.id,
      attachmentIds: [],
      status: "rejected",
      error: "Agent input is paused while Weavie restarts.",
    });
    expect(store.composerState(session)).toMatchObject({
      attachments: [{ label: "notes.txt:1:1-1:6 — why?", text: "plain\n\nComment:\nwhy?" }],
      error: "Agent input is paused while Weavie restarts.",
    });
  });

  it("removes a selection chip without telling the host", () => {
    const session = owner("selection-remove", "slot");
    store.attachAgentSelection(session, { label: "rows 2-4", text: "a" });
    store.removeComposerAttachment(session, store.composerState(session).attachments[0]!.id);
    expect(store.composerState(session).attachments).toEqual([]);
    expect(bridge.posted.some(({ name }) => name === "removeAttachment")).toBe(false);
  });

  it("clears only the acknowledged session after an accepted submission", () => {
    const kept = owner("remote-b", "slot-b");
    const sent = owner("remote-c", "slot-c");
    store.setComposerDraft(kept, "keep me");
    store.setComposerDraft(sent, "send me");
    expect(store.submitAgentTurn(sent, null)).toBe(true);
    const submission = bridge.posted.find(({ name }) => name === "submit");

    deliver("remote-c", "slot-c", "submissionState", {
      id: submission?.payload.id,
      attachmentIds: [],
      status: "accepted",
      error: "",
    });

    expect(store.composerState(sent).draft).toBe("");
    expect(store.composerState(kept).draft).toBe("keep me");
    expect([...drafts.values()]).toEqual(["keep me"]);
  });

  it.each([null, "compact"])("preserves edits across a held %s submission receipt", (command) => {
    const invocation =
      command === null ? null : { kind: "providerCommand" as const, name: command };
    const session = owner(`receipt-${command}`, "draft");
    store.setComposerDraft(session, "first");
    expect(store.submitAgentTurn(session, invocation)).toBe(true);
    const first = bridge.posted.at(-1)!.payload.id;
    store.setComposerDraft(session, "second");
    store.setComposerDraft(session, "first");
    expect(store.submitAgentTurn(session, invocation)).toBe(false);
    deliver(`receipt-${command}`, "draft", "submissionState", {
      id: first,
      attachmentIds: [],
      status: "accepted",
      error: "",
    });
    expect(store.composerState(session).draft).toBe("first");
    expect([...drafts.values()]).toEqual(["first"]);
    expect(store.submitAgentTurn(session, invocation)).toBe(true);
    const second = bridge.posted.at(-1)!.payload.id;
    deliver(`receipt-${command}`, "draft", "submissionState", {
      id: first,
      attachmentIds: [],
      status: "accepted",
      error: "",
    });
    expect(store.composerState(session).pendingSubmission?.id).toBe(second);
    deliver(`receipt-${command}`, "draft", "submissionState", {
      id: second,
      attachmentIds: [],
      status: "accepted",
      error: "",
    });
    expect(store.composerState(session).draft).toBe("");
    expect(bridge.posted.filter(({ name }) => name === "submit")).toHaveLength(2);
  });

  it("submits provider commands semantically while leaving staged attachments alone", async () => {
    const session = owner("remote-command", "slot-command");
    const event = pasteEvent(new Blob([new Uint8Array([1])], { type: "image/png" }));
    store.setComposerDraft(session, "/compact");
    expect(store.captureAgentImagePaste(event, session)).toBe(true);
    await flushAsyncWork();

    expect(store.submitAgentTurn(session, { kind: "providerCommand", name: "compact" })).toBe(true);
    const submission = bridge.posted.find(({ name }) => name === "submit");
    expect(submission?.payload).toMatchObject({
      prompt: "/compact",
      kind: "providerCommand",
      commandName: "compact",
      attachmentIds: [],
    });

    deliver("remote-command", "slot-command", "submissionState", {
      id: submission?.payload.id,
      attachmentIds: [],
      status: "accepted",
      error: "",
    });
    expect(store.composerState(session).attachments).toHaveLength(1);
  });

  it("keeps an aside draft and images through upload and rejection, then claims only its accepted images", async () => {
    const session = owner("remote-aside", "slot-aside");
    store.setComposerDraft(session, "/btw describe it");
    store.captureAgentImagePaste(
      pasteEvent(new Blob([new Uint8Array([1])], { type: "image/png" })),
      session,
    );
    expect(
      store.submitAgentAside(session, "weavie.agent.askAside", "describe it", null, "btw"),
    ).toBe(false);
    await flushAsyncWork();
    const attachmentId = store.composerState(session).attachments[0]!.id;
    expect(
      store.submitAgentAside(session, "weavie.agent.askAside", "describe it", null, "btw"),
    ).toBe(false);
    expect(bridge.invokeCommand).not.toHaveBeenCalled();
    deliver("remote-aside", "slot-aside", "attachmentState", {
      id: attachmentId,
      status: "ready",
      error: "",
    });
    bridge.invokeCommand.mockResolvedValueOnce({ ok: false, error: "Fork unavailable" });
    expect(
      store.submitAgentAside(session, "weavie.agent.askAside", "describe it", null, "btw"),
    ).toBe(true);
    expect(
      store.submitAgentAside(session, "weavie.agent.askAside", "describe it", null, "btw"),
    ).toBe(false);
    expect(store.composerState(session).draft).toBe("/btw describe it");
    store.setComposerDraft(session, "edited while opening");
    expect(bridge.invokeCommand).toHaveBeenCalledWith(session, "weavie.agent.askAside", {
      question: "describe it",
      kind: "prompt",
      commandName: "",
      submissionId: expect.any(String),
      attachmentIds: [attachmentId],
      selections: [],
    });
    await flushAsyncWork();
    expect(store.composerState(session)).toMatchObject({
      draft: "edited while opening",
      pendingSubmission: null,
      error: "Fork unavailable",
    });
    expect(store.composerState(session).attachments).toHaveLength(1);

    const other = owner("remote-aside", "other-slot");
    store.setComposerDraft(other, "keep this draft");
    bridge.invokeCommand.mockResolvedValueOnce({ ok: true });
    expect(
      store.submitAgentAside(session, "weavie.agent.askAside", "describe it", null, "btw"),
    ).toBe(true);
    store.setComposerDraft(session, "next question");
    store.captureAgentImagePaste(
      pasteEvent(new Blob([new Uint8Array([2])], { type: "image/png" })),
      session,
    );
    await flushAsyncWork();
    expect(store.composerState(session)).toMatchObject({
      draft: "next question",
      pendingSubmission: null,
      error: null,
    });
    expect(store.composerState(session).attachments).toHaveLength(1);
    expect(store.composerState(session).attachments[0]!.id).not.toBe(attachmentId);
    expect(store.composerState(other).draft).toBe("keep this draft");
  });

  it.each([
    "providerCommand",
    "mcpPrompt",
  ] as const)("preserves %s identity in a fork submission", async (kind) => {
    const session = owner("aside-command", kind);
    store.setComposerDraft(session, "/btw /review details");
    bridge.invokeCommand.mockResolvedValueOnce({ ok: true });
    expect(
      store.submitAgentAside(
        session,
        "weavie.agent.askAside",
        "/review details",
        { kind, name: "review" },
        "btw",
      ),
    ).toBe(true);
    expect(bridge.invokeCommand).toHaveBeenCalledWith(session, "weavie.agent.askAside", {
      question: "/review details",
      kind,
      commandName: "review",
      submissionId: expect.any(String),
      attachmentIds: [],
      selections: [],
    });
    await flushAsyncWork();
    expect(store.composerState(session).draft).toBe("");
  });

  it("accepts an image-only aside and rejects an empty aside", async () => {
    const session = owner("image-only", "aside");
    store.setComposerDraft(session, "/btw");
    expect(store.submitAgentAside(session, "weavie.agent.askAside", "", null, "btw")).toBe(false);
    expect(store.composerState(session).error).toContain("attach something");
    store.captureAgentImagePaste(
      pasteEvent(new Blob([new Uint8Array([1])], { type: "image/png" })),
      session,
    );
    await flushAsyncWork();
    const attachmentId = store.composerState(session).attachments[0]!.id;
    deliver("image-only", "aside", "attachmentState", {
      id: attachmentId,
      status: "ready",
      error: "",
    });
    bridge.invokeCommand.mockResolvedValueOnce({ ok: true });
    expect(store.submitAgentAside(session, "weavie.agent.askAside", "", null, "btw")).toBe(true);
    await flushAsyncWork();
    expect(store.composerState(session).attachments).toHaveLength(0);
    expect(bridge.invokeCommand).toHaveBeenCalledWith(session, "weavie.agent.askAside", {
      question: "",
      kind: "prompt",
      commandName: "",
      submissionId: expect.any(String),
      attachmentIds: [attachmentId],
      selections: [],
    });
  });

  it.each([
    true,
    false,
  ])("recovers a missed receipt after reload (accepted: %s)", async (accepted) => {
    const backend = `reload-receipt-${accepted}`;
    const session = owner(backend, "slot");
    store.setComposerDraft(session, "sent before reload");
    expect(store.submitAgentTurn(session, null)).toBe(true);
    const id = store.composerState(session).pendingSubmission!.id;
    bridge.sessions.delete(`${backend}\u0000slot`);
    bridge.request.mockResolvedValueOnce(accepted);
    const reloaded = owner(backend, "slot");
    await flushAsyncWork();

    expect(bridge.request).toHaveBeenCalledWith("submissionAccepted", id);
    expect(store.composerState(reloaded)).toMatchObject({
      draft: accepted ? "" : "sent before reload",
      pendingSubmission: null,
      error: accepted ? null : expect.stringContaining("no record"),
    });
    expect(bridge.posted.filter(({ name }) => name === "submit")).toHaveLength(1);
  });

  it("preserves an edit made while a reload is checking the submitted draft", async () => {
    const session = owner("reload-edited", "slot");
    store.setComposerDraft(session, "same words");
    store.submitAgentTurn(session, null);
    bridge.sessions.delete("reload-edited\u0000slot");
    bridge.request.mockResolvedValueOnce(true);
    const reloaded = owner("reload-edited", "slot");
    store.setComposerDraft(reloaded, "same words");
    await flushAsyncWork();
    expect(store.composerState(reloaded).draft).toBe("same words");
  });

  it("restores a draft into a new session incarnation for the same backend and slot", () => {
    const session = owner("remote-reload", "slot-reload");
    store.setComposerDraft(session, "long response");

    bridge.sessions.delete("remote-reload\u0000slot-reload");
    const reloaded = owner("remote-reload", "slot-reload");

    expect(store.composerState(reloaded).draft).toBe("long response");
  });

  it("isolates persisted drafts by backend and slot and removes empty drafts", () => {
    const first = owner("remote-isolation", "slot-one");
    const second = owner("remote-isolation", "slot-two");
    const third = owner("other-backend", "slot-one");

    store.setComposerDraft(first, "first");
    store.setComposerDraft(second, "second");
    store.setComposerDraft(third, "third");
    store.setComposerDraft(second, "");

    expect(store.composerState(first).draft).toBe("first");
    expect(store.composerState(second).draft).toBe("");
    expect(store.composerState(third).draft).toBe("third");
    expect([...drafts.values()].sort()).toEqual(["first", "third"]);
  });
});

describe("BTW reply composers", () => {
  it("returns a refused standalone comment to its BTW and opens the reply box", () => {
    const session = owner("side-comment", "slot");
    const target = store.conversationSelections(session, { id: "side", unavailable: () => null });
    const reply = store.replyComposer(session, "side");
    target.sendSelection({ label: "Caller", text: "Lookup" }, "which one?");
    const message = bridge.posted.find(({ name }) => name === "replyAside")!;
    expect(message.payload).toMatchObject({
      conversationId: "side",
      submission: { prompt: "which one?", selections: [{ text: "Lookup" }] },
    });
    deliver("side-comment", "slot", "submissionState", {
      id: (message.payload.submission as { id: string }).id,
      attachmentIds: [],
      status: "rejected",
      error: "The agent is busy.",
    });
    expect(reply.state()).toMatchObject({
      replyOpen: true,
      attachments: [{ label: "Caller — which one?", text: "Lookup\n\nComment:\nwhich one?" }],
      error: "The agent is busy.",
    });
    expect(store.composerState(session).attachments).toHaveLength(0);
  });

  it("owns images and receipts independently from the main draft and other replies", async () => {
    const session = owner("reply-owners", "slot");
    store.setComposerDraft(session, "main stays");
    const reply = store.replyComposer(session, "first");
    const other = store.replyComposer(session, "second");
    other.setDraft("other stays");
    reply.uploadImage(new Blob([new Uint8Array([1])], { type: "image/png" }));
    expect(reply.submit()).toBe(false);
    await flushAsyncWork();
    const id = reply.state().attachments[0]!.id;
    deliver("reply-owners", "slot", "attachmentState", { id, status: "ready", error: "" });
    expect(reply.submit()).toBe(true);
    const message = [...bridge.posted].reverse().find((item) => item.name === "replyAside")!;
    expect(message.payload).toEqual({
      conversationId: "first",
      submission: {
        id: expect.any(String),
        prompt: "",
        kind: "prompt",
        commandName: "",
        attachmentIds: [id],
        selections: [],
      },
    });
    const submission = message.payload.submission as { id: string };
    deliver("reply-owners", "slot", "submissionState", {
      id: submission.id,
      status: "rejected",
      attachmentIds: [],
      error: "Try again",
    });
    expect(reply.state().attachments).toHaveLength(1);
    expect(reply.state().error).toBe("Try again");
    expect(reply.submit()).toBe(true);
    const acceptedId = reply.state().pendingSubmission!.id;
    reply.setDraft("new text while sending");
    reply.uploadImage(new Blob([new Uint8Array([2])], { type: "image/png" }));
    deliver("reply-owners", "slot", "submissionState", {
      id: acceptedId,
      status: "accepted",
      attachmentIds: [id],
      error: "",
    });
    expect(reply.state().draft).toBe("new text while sending");
    expect(reply.state().attachments).toHaveLength(1);
    expect(reply.state().attachments[0]!.id).not.toBe(id);
    expect(store.composerState(session).draft).toBe("main stays");
    expect(store.composerState(session).attachments).toHaveLength(0);
    expect(other.state().draft).toBe("other stays");
    expect(store.replyComposer(session, "first").state()).toBe(reply.state());
    await flushAsyncWork();
  });

  it("closes an open reply when it's accepted, whichever view of the reply is mounted", () => {
    const session = owner("reply-open", "slot");
    const reply = store.replyComposer(session, "aside");
    const submit = (text: string): string => {
      reply.setDraft(text);
      expect(reply.submit()).toBe(true);
      return reply.state().pendingSubmission!.id;
    };
    const settle = (id: string, status: "accepted" | "rejected") =>
      deliver("reply-open", "slot", "submissionState", {
        id,
        status,
        attachmentIds: [],
        error: status === "rejected" ? "Try again" : "",
      });

    reply.setOpen(true);
    settle(submit("first"), "rejected");
    expect(reply.state().replyOpen).toBe(true);

    const typedWhileSending = submit("second");
    reply.setDraft("more");
    settle(typedWhileSending, "accepted");
    expect(reply.state().replyOpen).toBe(true);

    const accepted = submit("third");
    // A rebuilt aside card reacquires the same reply rather than holding its own copy.
    const remounted = store.replyComposer(session, "aside");
    settle(accepted, "accepted");
    expect(remounted.state().replyOpen).toBe(false);
  });

  it("releases every draft owner's preview when the session is disposed", async () => {
    const current = ensureSession("reply-dispose", "slot");
    const revoke = vi.spyOn(URL, "revokeObjectURL");
    const image = new Blob([new Uint8Array([1])], { type: "image/png" });
    const reply = store.replyComposer(current.client, "first");
    store.uploadAgentImage(current.client, image);
    reply.uploadImage(image);
    const previews = [store.composerState(current.client), reply.state()].map(
      (state) => (state.attachments[0] as { previewUrl: string }).previewUrl,
    );
    Object.assign(current.client, { closed: true });
    current.dispose();
    for (const preview of previews) expect(revoke).toHaveBeenCalledWith(preview);
    const count = bridge.posted.length;
    await flushAsyncWork();
    expect(bridge.posted).toHaveLength(count);
    revoke.mockRestore();
  });

  it("invalidates captured reply owners on reset without resurrecting or leaking drafts", async () => {
    const session = owner("reply-stale", "slot");
    const stale = store.replyComposer(session, "first");
    stale.setDraft("before reset");
    store.clearReplyComposers(session);
    const current = store.replyComposer(session, "first");
    current.setDraft("new conversation draft");
    const createUrl = vi.spyOn(URL, "createObjectURL");
    const image = new Blob([new Uint8Array([1])], { type: "image/png" });
    const posted = bridge.posted.length;
    stale.setDraft("late clipboard text");
    stale.uploadImage(image);
    stale.setError("late clipboard failure");
    expect(stale.captureImagePaste(pasteEvent(image))).toBe(false);
    expect(stale.submit()).toBe(false);
    await flushAsyncWork();
    expect(createUrl).not.toHaveBeenCalled();
    expect(bridge.posted).toHaveLength(posted);
    expect(current.state().draft).toBe("new conversation draft");
    expect(current.state().attachments).toHaveLength(0);
    expect(current.state().error).toBeNull();
    expect(stale.state().draft).toBe("");
    createUrl.mockRestore();
  });

  it("cleans reply uploads on generation reset without touching the main composer", async () => {
    const session = owner("reply-reset", "slot");
    const reply = store.replyComposer(session, "first");
    const image = new Blob([new Uint8Array([1])], { type: "image/png" });
    store.uploadAgentImage(session, image);
    reply.uploadImage(image);
    await flushAsyncWork();
    const id = reply.state().attachments[0]!.id;
    store.clearReplyComposers(session);
    expect(reply.state().attachments).toHaveLength(0);
    expect(store.composerState(session).attachments).toHaveLength(1);
    expect(bridge.posted).toContainEqual(
      expect.objectContaining({ name: "removeAttachment", payload: { id } }),
    );
    deliver("reply-reset", "slot", "attachmentState", { id, status: "ready", error: "" });
    expect(reply.state().attachments).toHaveLength(0);
    store.replyComposer(session, "first").uploadImage(image);
    store.clearReplyComposer(session, "first");
    const count = bridge.posted.filter((item) => item.name === "uploadAttachment").length;
    await flushAsyncWork();
    expect(bridge.posted.filter((item) => item.name === "uploadAttachment")).toHaveLength(count);
  });
});

function pasteEvent(blob: Blob): ClipboardEvent {
  return {
    clipboardData: {
      items: {
        0: { kind: "file", type: blob.type, getAsFile: () => blob },
        length: 1,
      },
    },
    preventDefault: vi.fn(),
    stopImmediatePropagation: vi.fn(),
  } as unknown as ClipboardEvent;
}

async function flushAsyncWork(): Promise<void> {
  await Promise.resolve();
  await Promise.resolve();
  await Promise.resolve();
}

describe("command learning receipts", () => {
  it("learns accepted commands once, never rejected submissions or their arguments", () => {
    learning.record.mockClear();
    const session = owner("learning", "session");
    store.setComposerDraft(session, "/review private arguments");
    const submit = () => {
      expect(
        store.submitAgentTurn(session, { kind: "providerCommand", name: "review", query: "rev" }),
      ).toBe(true);
      return store.composerState(session).pendingSubmission!.id;
    };
    const receipt = (id: string, status: string) =>
      deliver("learning", "session", "submissionState", {
        id,
        status,
        attachmentIds: [],
        error: "refused",
      });
    const rejected = submit();
    receipt(rejected, "rejected");
    expect(learning.record).not.toHaveBeenCalled();
    const accepted = submit();
    receipt(accepted, "accepted");
    receipt(accepted, "accepted");
    expect(learning.record).toHaveBeenCalledExactlyOnceWith(
      "learning",
      "providerCommand:review",
      "rev",
    );
  });
});
