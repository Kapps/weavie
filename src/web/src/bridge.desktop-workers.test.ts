import { expect, it, vi } from "vitest";
import type { SessionCatalogEntry } from "./messaging/host-connection";
import { type MessageEnvelope, parseEnvelope } from "./messaging/message-envelope";

vi.mock("./messaging/websocket-codec", () => ({
  initWebSocketCodec: async () => {},
  encodeWebSocketMessage: (text: string) => new TextEncoder().encode(text),
  decodeWebSocketMessage: (bytes: Uint8Array) => new TextDecoder().decode(bytes),
  WEBSOCKET_PING: "ping",
}));

const reply = (request: MessageEnvelope, payload: unknown): MessageEnvelope => ({
  ...request,
  kind: "response",
  payload,
});

const sockets: WorkerSocket[] = [];

class WorkerSocket {
  static CONNECTING = 0;
  static OPEN = 1;
  readyState = WorkerSocket.CONNECTING;
  onopen: (() => void) | null = null;
  onmessage: ((event: { data: ArrayBuffer }) => void) | null = null;
  onclose: ((event: { code: number; reason: string }) => void) | null = null;
  private hello: MessageEnvelope | null = null;

  constructor() {
    sockets.push(this);
  }

  open(): void {
    this.readyState = WorkerSocket.OPEN;
    this.onopen?.();
  }

  close(): void {
    this.readyState = 3;
  }

  drop(): void {
    this.close();
    this.onclose?.({ code: 1006, reason: "gone" });
  }

  send(bytes: Uint8Array): void {
    const request = parseEnvelope(new TextDecoder().decode(bytes));
    if (request?.feature === "connection") this.hello = request;
    if (request?.feature === "lifecycle")
      queueMicrotask(() => this.receive(reply(request, { ok: true })));
  }

  answerHello(buildNumber: string, hostIncarnation: string, sessions: SessionCatalogEntry[]): void {
    if (this.hello === null) throw new Error("Expected a worker hello request");
    this.receive(reply(this.hello, { buildNumber, hostIncarnation, sessions, home: null }));
  }

  catalog(sessions: SessionCatalogEntry[]): void {
    this.receive({
      scope: "host",
      session: null,
      kind: "event",
      requestId: null,
      feature: "sessions",
      name: "catalog",
      payload: sessions,
      error: null,
    });
  }

  private receive(envelope: MessageEnvelope): void {
    const bytes = new TextEncoder().encode(JSON.stringify(envelope));
    this.onmessage?.({ data: bytes.buffer });
  }
}

function session(
  id: string,
  status: SessionCatalogEntry["status"],
  loaded: boolean,
): SessionCatalogEntry {
  return {
    id,
    address: loaded ? { slot: id, incarnation: id } : null,
    loaded,
    status,
    label: id,
    title: id,
    providerId: "acp",
    agentSurface: "structured",
    agentInputProtocol: 1,
    lastActiveAt: null,
    unseen: false,
    external: false,
    reloadRequired: null,
    repo: "/repo",
    repoLabel: "repo",
  };
}

it("reports the actual worker hello and loaded catalog to the local desktop through reconnect and removal", async () => {
  vi.useFakeTimers();
  const observations: unknown[] = [];
  const events = { addEventListener: () => {}, removeEventListener: () => {} };
  vi.stubGlobal("document", events);
  vi.stubGlobal("WebSocket", WorkerSocket);
  vi.stubGlobal("window", {
    location: new URL("http://desktop.test/"),
    ...events,
    __weaviePostMessage: (raw: string) => {
      const request = parseEnvelope(raw);
      if (request?.feature === "connection") {
        const hello = {
          device: { id: "desktop", name: "Desktop" },
          hostIncarnation: "desktop-one",
          buildNumber: "1.2.3.103",
          sessions: [session("local", "working", true)],
          home: { desktopUpdates: true, rail: { selected: null } },
        };
        queueMicrotask(() => window.__weavieReceive?.(JSON.stringify(reply(request, hello))));
      }
      if (
        request?.kind === "event" &&
        request.feature === "desktopWorkers" &&
        request.name === "observe"
      ) {
        observations.push(request.payload);
      }
    },
  });
  const { connectBackend, disconnectBackend, hostConnection } = await import("./bridge");
  const backendId = "remote:atlas";
  try {
    await hostConnection("local")?.connect();
    expect(observations).toEqual([]);
    connectBackend(backendId, "Atlas", async () => ({
      bridgeUrl: "ws://worker.test",
      resourceBase: "http://worker.test",
    }));
    await vi.waitFor(() => expect(sockets).toHaveLength(1));
    expect(observations).toEqual([]);

    const first = sockets[0]!;
    const parked = session("parked", "idle", false);
    first.open();
    expect(observations).toEqual([{ backendId, state: "opening" }]);
    first.answerHello("1.2.3.104", "worker-one", [session("unfocused", "idle", true), parked]);
    await vi.waitFor(() =>
      expect(observations.at(-1)).toEqual({
        backendId,
        state: "catalog",
        catalog: { incarnation: "worker-one", buildNumber: "1.2.3.104", hasLoadedSessions: true },
      }),
    );

    const reportsBeforeActivity = observations.length;
    first.catalog([session("unfocused", "working", true), parked]);
    await vi.waitFor(() =>
      expect(hostConnection(backendId)?.currentCatalog[0]?.status).toBe("working"),
    );
    expect(observations).toHaveLength(reportsBeforeActivity);

    first.catalog([parked]);
    await vi.waitFor(() =>
      expect(observations.at(-1)).toEqual({
        backendId,
        state: "catalog",
        catalog: { incarnation: "worker-one", buildNumber: "1.2.3.104", hasLoadedSessions: false },
      }),
    );
    first.drop();
    expect(observations.at(-1)).toEqual({ backendId, state: "dropped" });

    const reportsBeforeReconnect = observations.length;
    await vi.advanceTimersByTimeAsync(500);
    expect(sockets).toHaveLength(2);
    const second = sockets[1]!;
    second.open();
    second.answerHello("1.2.3.108", "worker-two", [session("waiting", "waiting", true)]);
    await vi.waitFor(() =>
      expect(observations.slice(reportsBeforeReconnect)).toEqual([
        { backendId, state: "opening" },
        {
          backendId,
          state: "catalog",
          catalog: { incarnation: "worker-two", buildNumber: "1.2.3.108", hasLoadedSessions: true },
        },
      ]),
    );
    disconnectBackend(backendId);
    expect(observations.at(-1)).toEqual({ backendId, state: "removed" });
  } finally {
    disconnectBackend(backendId);
    vi.useRealTimers();
    vi.unstubAllGlobals();
  }
});
