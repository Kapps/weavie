import { expect, it, vi } from "vitest";
import { ClientSessionState } from "./client-session-state";
import { MessageBus } from "./message-bus";

it("restores review metadata and the host revision alongside normalized editor tabs", async () => {
  const address = { slot: "main", incarnation: "restored" };
  const bus = new MessageBus("session", address, () => {});
  const state = new ClientSessionState(bus);
  const restored = Promise.withResolvers<void>();
  const unsubscribe = state.editor.subscribe((value) => {
    if (value !== null) restored.resolve();
  });
  const review = { mode: "unified", cursor: { path: "/w/file", line: 17 }, files: {} };
  bus.receive({
    scope: "session",
    session: address,
    kind: "event",
    requestId: null,
    feature: "editor",
    name: "restore",
    error: null,
    payload: {
      session: {
        active: "/w/file",
        open: [{ path: "/w/file", kind: null, viewState: null }],
        review,
      },
      revision: 4,
    },
  });
  await restored.promise;
  expect(state.editor.current).toEqual({
    session: { active: "/w/file", open: [{ path: "/w/file", viewState: null }], review },
    revision: 4,
  });
  unsubscribe();
  bus.close("Test complete");
});

it("counts language-server config as current only on the link that delivered it", async () => {
  const address = { slot: "main", incarnation: "lsp" };
  const bus = new MessageBus("session", address, () => {});
  const state = new ClientSessionState(bus);
  const config = (): void =>
    bus.receive({
      scope: "session",
      session: address,
      kind: "event",
      requestId: null,
      feature: "lsp",
      name: "config",
      error: null,
      payload: { workspace: "/w", revision: 0, servers: [] },
    });
  expect(state.lspIsCurrent).toBe(false);

  config();
  await vi.waitFor(() => expect(state.lspIsCurrent).toBe(true));

  bus.linkDropped("dropped");
  expect(state.lsp.current?.workspace).toBe("/w");
  expect(state.lspIsCurrent).toBe(false);

  config();
  await vi.waitFor(() => expect(state.lspIsCurrent).toBe(true));
  bus.close("Test complete");
});
