import { readFile } from "node:fs/promises";
import { createServer, type Server } from "node:http";
import { extname, join, normalize } from "node:path";
import { type WebSocket, WebSocketServer } from "ws";
import { CommandIds, type CommandInfo } from "../src/commands/types";
import { basename } from "../src/editor/fs-path";
import { DEFAULT_EDITOR_OPTIONS } from "../src/editor-options-defaults";
import type { HomeHello } from "../src/messaging/host-connection";
import type { AgentDefaults, EditorOptionsSpec } from "../src/messaging/protocol-types";
import {
  decodeWebSocketMessage,
  encodeWebSocketMessage,
  initWebSocketCodec,
  WEBSOCKET_PING,
} from "../src/messaging/websocket-codec";

export interface SessionAddress {
  slot: string;
  incarnation: string;
}

export interface MockSession {
  id: string;
  label: string;
  title: string;
  branch: string;
  branchTitle: string;
  address: SessionAddress | null;
  loaded: boolean;
  providerId: string;
  agentSurface: "terminal" | "structured";
  agentInputProtocol: number;
  status: "starting" | "working" | "needsInput" | "idle" | "waiting" | "watching" | "error";
  lastActiveAt: number | null;
  reloadRequired: string | null;
  external: boolean;
  repo: string;
  repoLabel: string;
  shellTerminals: string[];
}

export interface MockLiveSession extends MockSession {
  address: SessionAddress;
  loaded: true;
}

export interface MessageEnvelope {
  scope: "host" | "session";
  session: SessionAddress | null;
  kind: "event" | "request" | "response" | "cancel";
  requestId: string | null;
  feature: string;
  name: string;
  payload: unknown;
  error: string | null;
}

interface MessageSelector {
  scope: "host" | "session";
  session: SessionAddress | null;
  kind: MessageEnvelope["kind"];
  feature: string;
  name: string;
  requestId?: string;
}

interface MessageWaiter {
  selector: MessageSelector;
  after: number;
  resolve: (message: MessageEnvelope) => void;
  reject: (error: Error) => void;
  timer: ReturnType<typeof setTimeout>;
}

/** A catalog entry for a command a spec publishes, with the fields no spec varies filled in. */
export function mockCommand(
  info: Pick<CommandInfo, "id" | "title" | "runsIn" | "owner" | "executionLane" | "scope" | "keys">,
): CommandInfo {
  return { ...info, description: "", aliases: [], showInPalette: false };
}

/** The host's answer to what a session can open in the mock workspace, with its own folder on no branch. */
export function mockBranches(branches: string[]) {
  return { branches, folder: { path: "/workspace", branch: null } };
}

/** The command the Sessions surface invokes to create a session. */
export const NEW_SESSION_COMMAND = mockCommand({
  id: CommandIds.newSession,
  title: "New Session",
  runsIn: "core",
  owner: "backend",
  executionLane: "weavie.session.lifecycle",
  scope: "host",
  keys: [],
});

export function mockSession(id: string, label: string, providerId: string): MockLiveSession {
  const title = label.split("/").at(-1)?.replaceAll("-", " ") ?? label;
  return {
    id,
    label,
    title,
    branch: label,
    branchTitle: title,
    address: { slot: id, incarnation: `${id}-incarnation` },
    loaded: true,
    providerId,
    agentSurface: providerId === "claude" ? "terminal" : "structured",
    agentInputProtocol: providerId === "claude" ? 0 : 2,
    status: "idle",
    lastActiveAt: null,
    unseen: false,
    reloadRequired: null,
    external: false,
    repo: "/workspace",
    repoLabel: "workspace",
    shellTerminals: [`${id}-shell`],
  };
}

const MIME: Record<string, string> = {
  ".html": "text/html; charset=utf-8",
  ".js": "text/javascript; charset=utf-8",
  ".mjs": "text/javascript; charset=utf-8",
  ".css": "text/css; charset=utf-8",
  ".json": "application/json; charset=utf-8",
  ".svg": "image/svg+xml",
  ".wasm": "application/wasm",
  ".woff": "font/woff",
  ".woff2": "font/woff2",
  ".ttf": "font/ttf",
  ".map": "application/json",
};

const DEFAULT_LAYOUT = {
  root: {
    type: "split",
    dir: "row",
    weights: [0.4, 0.6],
    children: [
      {
        type: "split",
        dir: "column",
        weights: [0.5, 0.5],
        children: [
          { type: "pane", id: "p_agent", kind: "terminal:claude" },
          { type: "pane", id: "p_shell", kind: "terminal:shell" },
        ],
      },
      { type: "pane", id: "p_editor", kind: "editor" },
    ],
  },
  focused: "p_agent",
};

export const MOCK_AGENT_DEFAULTS: AgentDefaults = {
  defaultProvider: "claude",
  providers: [
    {
      id: "claude",
      name: "Claude Code",
      available: true,
      unavailableReason: null,
      warning: null,
      surface: "terminal",
    },
    {
      id: "acp",
      name: "ACP",
      available: true,
      unavailableReason: null,
      warning: null,
      surface: "structured",
    },
  ],
};

export interface MockHostOptions {
  distDir: string;
  buildNumber?: string;
  files?: Record<string, string>;
  sessions?: MockSession[];
  commandCatalog?: { commands: unknown[]; keybindings: unknown[] };
}

interface AgentHistoryState {
  generation: number;
  messages: Record<string, unknown>[];
  batchSize: number;
}

export class MockHost {
  readonly received: MessageEnvelope[] = [];
  readonly mediaRequests: Array<{ session: string; path: string; status: number }> = [];
  readonly agentHistoryRequests: SessionAddress[] = [];
  readonly agentHistoryBatches: SessionAddress[] = [];
  readonly files: Map<string, string>;

  private readonly media = new Map<string, Buffer>();
  private readonly distDir: string;
  private readonly commandCatalog: { commands: unknown[]; keybindings: unknown[] };
  private readonly buildNumber: string;
  private readonly http: Server;
  private readonly wss: WebSocketServer;
  private readonly waiters: MessageWaiter[] = [];
  private readonly handlers = new Set<{
    selector: MessageSelector;
    handler: (message: MessageEnvelope) => void;
  }>();
  private readonly agentHistories = new Map<string, AgentHistoryState>();
  private readonly agentItems = new Map<string, Map<string, number>>();
  private readonly agentOrdinals = new Map<string, number>();
  private readonly agentRevisions = new Map<string, number>();
  private readonly editorRevisions = new Map<string, number>();
  private readonly pausedAgentHistory = new Set<() => void>();
  private readonly pausedFileRequests: MessageEnvelope[] = [];
  private readonly deviceSettings = { ...MOCK_DEVICE_SETTINGS };
  private readonly machines = new Map<string, MockHost | null>();
  private socket: WebSocket | null = null;
  private firstPing = Promise.withResolvers<void>();
  private sessions: MockSession[];
  private pendingHello: MessageEnvelope | null = null;
  private helloPaused = false;
  private fileProviderPaused = false;
  private agentHistoryPauseAfterBatches: number | null = null;
  private requestSequence = 0;
  private port = 0;

  private constructor(
    distDir: string,
    files: Record<string, string>,
    sessions: MockSession[],
    commandCatalog: { commands: unknown[]; keybindings: unknown[] },
    buildNumber: string,
  ) {
    this.distDir = distDir;
    this.commandCatalog = commandCatalog;
    this.buildNumber = buildNumber;
    this.files = new Map(Object.entries(files));
    this.sessions = sessions;
    this.http = createServer((req, res) => void this.serveStatic(req.url ?? "/", res));
    this.wss = new WebSocketServer({ server: this.http, path: "/weavie-bridge" });
    this.wss.on("connection", (socket) => this.onConnection(socket));
  }

  static async start(options: MockHostOptions): Promise<MockHost> {
    await initWebSocketCodec();
    const host = new MockHost(
      options.distDir,
      options.files ?? {},
      options.sessions ?? [],
      options.commandCatalog ?? { commands: [], keybindings: [] },
      options.buildNumber ?? "test",
    );
    await new Promise<void>((resolve) => host.http.listen(0, "127.0.0.1", resolve));
    const address = host.http.address();
    if (address === null || typeof address === "string") {
      throw new Error("mock host failed to bind a TCP port");
    }
    host.port = address.port;
    return host;
  }

  get url(): string {
    return `http://127.0.0.1:${this.port}`;
  }

  get bridgeUrl(): string {
    return `ws://127.0.0.1:${this.port}/weavie-bridge`;
  }

  pageUrl(path = "/"): string {
    return `${this.url}${path}?weavie-bridge=${encodeURIComponent(this.bridgeUrl)}`;
  }

  checkpoint(): number {
    return this.received.length;
  }

  address(slot: string): SessionAddress {
    const address = this.sessions.find((session) => session.id === slot)?.address;
    if (address === undefined || address === null) {
      throw new Error(`mock host has no live session '${slot}'`);
    }
    return address;
  }

  setSessions(sessions: MockSession[]): void {
    this.sessions = sessions;
    if (this.socket !== null && this.socket.readyState === this.socket.OPEN) {
      this.publishHost("sessions", "catalog", sessions);
    }
  }

  /** Sets a device setting group the next hello carries. */
  setDeviceSetting(name: string, value: unknown): void {
    this.deviceSettings[name] = value;
  }

  /** What the next hello says the page's window is opened on. */
  workspace: HomeHello["workspace"] = { machine: null, switches: false };

  /** Adds a remote machine, whose workspace for this page is `workspace`, or null while none was picked there. */
  setMachine(name: string, workspace: MockHost | null): void {
    this.machines.set(name, workspace);
    this.publishMachines();
  }

  removeMachine(name: string): void {
    this.machines.delete(name);
    this.publishMachines();
  }

  private remoteAgents(): { name: string }[] {
    return [...this.machines.keys()].map((name) => ({ name }));
  }

  private publishMachines(): void {
    if (this.socket !== null && this.socket.readyState === this.socket.OPEN) {
      this.publishHost("remoteAgents", "changed", { agents: this.remoteAgents() });
    }
  }

  setMedia(sessionIncarnation: string, path: string, bytes: Buffer): void {
    this.media.set(JSON.stringify([sessionIncarnation, path]), bytes);
  }

  setAgentHistory(session: string | SessionAddress, history: AgentHistoryState): void {
    const address = typeof session === "string" ? this.address(session) : session;
    const key = this.addressKey(address);
    this.agentHistories.set(key, history);
    this.agentItems.delete(key);
    this.agentOrdinals.set(key, history.messages.length);
    this.agentRevisions.set(key, history.messages.length);
  }

  pauseAgentHistoryAfterBatches(batches: number): void {
    this.agentHistoryPauseAfterBatches = this.agentHistoryBatches.length + batches;
  }

  resumeAgentHistory(): void {
    this.agentHistoryPauseAfterBatches = null;
    for (const release of this.pausedAgentHistory) release();
  }

  publishHost(feature: string, name: string, payload: unknown): void {
    if (feature === "settings" && name in this.deviceSettings) {
      this.deviceSettings[name] = payload;
    }
    this.send({
      scope: "host",
      session: null,
      kind: "event",
      requestId: null,
      feature,
      name,
      payload,
      error: null,
    });
  }

  publishSession(
    session: string | SessionAddress,
    feature: string,
    name: string,
    payload: unknown,
  ): void {
    this.send(
      this.sessionEvent(
        session,
        feature,
        name,
        this.stampEditorEdit(session, feature, name, payload),
      ),
    );
  }

  // Like the real host: every tab edit carries the next editor revision and a restore the current one.
  private stampEditorEdit(
    session: string | SessionAddress,
    feature: string,
    name: string,
    payload: unknown,
  ): unknown {
    const edit = ["openFile", "openOverlay", "closeTab"].includes(name);
    if (feature !== "editor" || (!edit && name !== "restore")) return payload;
    const key = this.addressKey(typeof session === "string" ? this.address(session) : session);
    const revision = (this.editorRevisions.get(key) ?? 1) + (edit ? 1 : 0);
    this.editorRevisions.set(key, revision);
    return { ...(payload as object), revision };
  }

  publishAgentPane(session: string | SessionAddress, message: Record<string, unknown>): void {
    const address = typeof session === "string" ? this.address(session) : session;
    this.publishSession(address, "agent", "pane", this.agentMessage(address, message));
  }

  publishAgentPaneBatch(
    session: string | SessionAddress,
    messages: Record<string, unknown>[],
  ): void {
    const address = typeof session === "string" ? this.address(session) : session;
    this.publishSession(address, "agent", "paneBatch", {
      messages: messages.map((message) => this.agentMessage(address, message)),
    });
  }

  private sessionEvent(
    session: string | SessionAddress,
    feature: string,
    name: string,
    payload: unknown,
  ): MessageEnvelope {
    return {
      scope: "session",
      session: typeof session === "string" ? this.address(session) : session,
      kind: "event",
      requestId: null,
      feature,
      name,
      payload,
      error: null,
    };
  }

  requestSession(
    session: string | SessionAddress,
    feature: string,
    name: string,
    payload: unknown,
  ): Promise<MessageEnvelope> {
    const address = typeof session === "string" ? this.address(session) : session;
    return this.request("session", address, feature, name, payload);
  }

  requestHost(feature: string, name: string, payload: unknown): Promise<MessageEnvelope> {
    return this.request("host", null, feature, name, payload);
  }

  private request(
    scope: "host" | "session",
    session: SessionAddress | null,
    feature: string,
    name: string,
    payload: unknown,
  ): Promise<MessageEnvelope> {
    const requestId = `mock-${++this.requestSequence}`;
    const response = this.waitFor({ scope, session, kind: "response", feature, name, requestId });
    this.send({
      scope,
      session,
      kind: "request",
      requestId,
      feature,
      name,
      payload,
      error: null,
    });
    return response;
  }

  respond(request: MessageEnvelope, payload: unknown): void {
    if (request.kind !== "request" || request.requestId === null) {
      throw new Error("only a request envelope can be answered");
    }
    this.send(this.response(request, payload));
  }

  respondError(request: MessageEnvelope, error: string): void {
    this.send({ ...this.response(request, null), error });
  }

  private response(request: MessageEnvelope, payload: unknown): MessageEnvelope {
    return {
      scope: request.scope,
      session: request.session,
      kind: "response",
      requestId: request.requestId,
      feature: request.feature,
      name: request.name,
      payload,
      error: null,
    };
  }

  waitUntilConnected(after = 0): Promise<MessageEnvelope> {
    return this.waitForHost("request", "connection", "hello", after);
  }

  /** The latest connection's first heartbeat or recovery probe, even while hello is paused. */
  async waitForPing(): Promise<void> {
    await this.waitUntilConnected();
    await this.firstPing.promise;
  }

  waitForHost(
    kind: MessageEnvelope["kind"],
    feature: string,
    name: string,
    after = 0,
  ): Promise<MessageEnvelope> {
    return this.waitFor({ scope: "host", session: null, kind, feature, name }, after);
  }

  waitForSession(
    session: string | SessionAddress,
    kind: MessageEnvelope["kind"],
    feature: string,
    name: string,
    after = 0,
  ): Promise<MessageEnvelope> {
    return this.waitFor(
      {
        scope: "session",
        session: typeof session === "string" ? this.address(session) : session,
        kind,
        feature,
        name,
      },
      after,
    );
  }

  onSession(
    session: string | SessionAddress,
    kind: MessageEnvelope["kind"],
    feature: string,
    name: string,
    handler: (message: MessageEnvelope) => void,
  ): () => void {
    const subscription = {
      selector: {
        scope: "session" as const,
        session: typeof session === "string" ? this.address(session) : session,
        kind,
        feature,
        name,
      },
      handler,
    };
    this.handlers.add(subscription);
    return () => this.handlers.delete(subscription);
  }

  onHost(
    kind: MessageEnvelope["kind"],
    feature: string,
    name: string,
    handler: (message: MessageEnvelope) => void,
  ): () => void {
    const subscription = {
      selector: { scope: "host" as const, session: null, kind, feature, name },
      handler,
    };
    this.handlers.add(subscription);
    return () => this.handlers.delete(subscription);
  }

  pauseHello(): void {
    this.helloPaused = true;
  }

  resumeHello(): void {
    this.helloPaused = false;
    if (this.pendingHello !== null) {
      const request = this.pendingHello;
      this.pendingHello = null;
      this.respond(request, this.hello());
    }
  }

  pauseFileProvider(): void {
    this.fileProviderPaused = true;
  }

  resumeFileProvider(): void {
    this.fileProviderPaused = false;
    for (const request of this.pausedFileRequests.splice(0)) {
      this.answerFileProvider(request);
    }
  }

  disconnectBridge(): void {
    this.socket?.terminate();
  }

  /** Leaves the page's connection open but reads and answers nothing more on it, as a dead network path does. */
  silenceBridge(): void {
    this.socket?.removeAllListeners("message");
  }

  async close(): Promise<void> {
    this.socket?.terminate();
    this.wss.close();
    for (const waiter of this.waiters.splice(0)) {
      clearTimeout(waiter.timer);
      waiter.reject(new Error("mock host closed"));
    }
    this.http.closeAllConnections();
    await new Promise<void>((resolve) => this.http.close(() => resolve()));
  }

  private onConnection(socket: WebSocket): void {
    this.socket = socket;
    const firstPing = Promise.withResolvers<void>();
    this.firstPing = firstPing;
    socket.binaryType = "arraybuffer";
    socket.on("message", (data) => {
      const raw = decodeWebSocketMessage(new Uint8Array(data as ArrayBuffer));
      if (raw === WEBSOCKET_PING) {
        firstPing.resolve();
        socket.send(encodeWebSocketMessage(raw));
      } else this.onMessage(raw);
    });
  }

  private onMessage(raw: string): void {
    let message: MessageEnvelope;
    try {
      message = JSON.parse(raw) as MessageEnvelope;
    } catch {
      return;
    }
    if (!validEnvelope(message)) {
      return;
    }
    const index = this.received.push(message) - 1;
    let handled = false;
    for (const subscription of [...this.handlers]) {
      if (matches(message, subscription.selector)) {
        handled = true;
        subscription.handler(message);
      }
    }
    for (const waiter of [...this.waiters]) {
      if (index >= waiter.after && matches(message, waiter.selector)) {
        this.waiters.splice(this.waiters.indexOf(waiter), 1);
        clearTimeout(waiter.timer);
        waiter.resolve(message);
      }
    }

    if (
      message.kind === "request" &&
      message.scope === "host" &&
      message.feature === "connection" &&
      message.name === "hello"
    ) {
      if (this.helloPaused) {
        this.pendingHello = message;
      } else {
        this.respond(message, this.hello());
      }
      return;
    }
    // The composer reads its workflows whenever Sessions opens; a spec that doesn't stage any offers none.
    if (
      !handled &&
      message.kind === "request" &&
      message.scope === "host" &&
      message.feature === "sessionCreation" &&
      message.name === "workflows"
    ) {
      this.respond(message, {
        workflows: [],
        providers: [],
        default: null,
        defaultProblem: null,
        automaticSuggestions: false,
      });
      return;
    }
    if (!handled && message.feature === "machines" && message.name === "connect") {
      const { machine } = message.payload as { machine: string };
      const workspace = this.machines.get(machine) ?? null;
      this.respond(message, {
        address: workspace === null ? null : `${workspace.url}/?token=mock`,
        folder: null,
        recognisable: true,
      });
      return;
    }
    if (
      message.kind === "request" &&
      message.scope === "session" &&
      message.feature === "lifecycle" &&
      message.name === "sync"
    ) {
      const session = this.sessions.find(
        (candidate) =>
          candidate.address?.slot === message.session?.slot &&
          candidate.address.incarnation === message.session?.incarnation,
      );
      if (session !== undefined) {
        this.publishSession(message.session!, "terminal.shell", "catalog", {
          terminalIds: session.shellTerminals,
        });
      }
      this.respond(message, { ok: true });
      return;
    }
    this.answerFileProvider(message);
  }

  private async streamAgentHistory(
    url: URL,
    response: import("node:http").ServerResponse,
  ): Promise<void> {
    const address = {
      slot: url.searchParams.get("slot") ?? "",
      incarnation: url.searchParams.get("incarnation") ?? "",
    };
    if (!this.sessions.some((session) => sameAddress(session.address, address))) {
      response.writeHead(404).end("unknown session");
      return;
    }
    this.agentHistoryRequests.push(address);
    const state = this.agentHistories.get(this.addressKey(address)) ?? {
      generation: 0,
      messages: [],
      batchSize: 64,
    };
    const after =
      Number(url.searchParams.get("knownGeneration")) === state.generation
        ? Number(url.searchParams.get("knownRevision"))
        : 0;
    const records = state.messages.flatMap((message, index) =>
      index + 1 > after
        ? [
            {
              ...message,
              generation: state.generation,
              ordinal: index + 1,
              revision: index + 1,
              textOffset: 0,
              textLength: typeof message.text === "string" ? message.text.length : 0,
            },
          ]
        : [],
    );
    const baseline = {
      generation: state.generation,
      revision: state.messages.length,
      count: records.length,
    };
    response.writeHead(200, {
      "content-type": "application/x-ndjson",
      "access-control-allow-origin": "*",
    });
    for (let before = records.length; before > 0; before -= state.batchSize) {
      if (response.destroyed) return;
      if (
        this.agentHistoryPauseAfterBatches !== null &&
        this.agentHistoryBatches.length >= this.agentHistoryPauseAfterBatches
      ) {
        await new Promise<void>((resolve) => {
          const release = () => {
            this.pausedAgentHistory.delete(release);
            response.off("close", release);
            resolve();
          };
          this.pausedAgentHistory.add(release);
          response.once("close", release);
        });
      }
      if (response.destroyed) return;
      response.write(
        `${JSON.stringify({
          ...baseline,
          messages: records.slice(Math.max(0, before - state.batchSize), before),
          blocks: [],
          complete: false,
        })}\n`,
      );
      this.agentHistoryBatches.push(address);
      if (response.writableNeedDrain) {
        await new Promise<void>((resolve) => {
          const release = () => {
            response.off("drain", release);
            response.off("close", release);
            resolve();
          };
          response.once("drain", release);
          response.once("close", release);
        });
      }
    }
    response.end(`${JSON.stringify({ ...baseline, messages: [], blocks: [], complete: true })}\n`);
  }

  private answerFileProvider(message: MessageEnvelope): void {
    if (
      message.kind !== "request" ||
      message.scope !== "session" ||
      message.feature !== "files" ||
      !["stat", "read", "write"].includes(message.name)
    ) {
      return;
    }
    if (this.fileProviderPaused) {
      this.pausedFileRequests.push(message);
      return;
    }
    const payload = message.payload as { path?: unknown; content?: unknown };
    const path = String(payload.path ?? "");
    const content = this.files.get(path);
    const stat = {
      exists: content !== undefined,
      isDirectory: false,
      mtimeMs: content === undefined ? 0 : 1,
      ctimeMs: content === undefined ? 0 : 1,
      size: content?.length ?? 0,
    };
    if (message.name === "stat") {
      this.respond(message, stat);
    } else if (message.name === "read") {
      this.respond(message, {
        ok: content !== undefined,
        content: content ?? null,
        stat,
        code: content === undefined ? "FileNotFound" : null,
        error: null,
      });
    } else {
      const next = String(payload.content ?? "");
      this.files.set(path, next);
      this.respond(message, {
        ok: true,
        stat: {
          exists: true,
          isDirectory: false,
          mtimeMs: 2,
          ctimeMs: 1,
          size: next.length,
        },
        error: null,
      });
    }
  }

  private send(message: MessageEnvelope): void {
    this.sendText(JSON.stringify(message));
  }

  private sendText(data: string): void {
    if (this.socket === null || this.socket.readyState !== this.socket.OPEN) {
      throw new Error("mock host has no connected page");
    }
    this.socket.send(encodeWebSocketMessage(data));
  }

  private addressKey(address: SessionAddress): string {
    return `${address.slot}\0${address.incarnation}`;
  }

  private agentMessage(
    address: SessionAddress,
    message: Record<string, unknown>,
  ): Record<string, unknown> {
    const key = this.addressKey(address);
    const itemId = typeof message.itemId === "string" ? message.itemId : "";
    const itemKey =
      itemId.length === 0
        ? null
        : JSON.stringify([message.threadId ?? null, message.turnId ?? null, itemId]);
    let ordinal = itemKey === null ? undefined : this.agentItems.get(key)?.get(itemKey);
    if (ordinal === undefined) {
      ordinal = (this.agentOrdinals.get(key) ?? 0) + 1;
      this.agentOrdinals.set(key, ordinal);
      if (itemKey !== null && message.type !== "item-completed") {
        let items = this.agentItems.get(key);
        if (items === undefined) {
          items = new Map<string, number>();
          this.agentItems.set(key, items);
        }
        items.set(itemKey, ordinal);
      }
    } else if (message.type === "item-completed") {
      if (itemKey !== null) {
        this.agentItems.get(key)?.delete(itemKey);
      }
    }
    const revision = (this.agentRevisions.get(key) ?? 0) + 1;
    this.agentRevisions.set(key, revision);
    const text = typeof message.text === "string" ? message.text : null;
    return {
      ...message,
      generation: this.agentHistories.get(key)?.generation ?? 0,
      ordinal,
      revision,
      textOffset: 0,
      textLength: text?.length ?? 0,
    };
  }

  private waitFor(selector: MessageSelector, after = 0): Promise<MessageEnvelope> {
    const existing = this.received.find(
      (message, index) => index >= after && matches(message, selector),
    );
    if (existing !== undefined) {
      return Promise.resolve(existing);
    }
    // This wait fires before Playwright's own per-test timeout (see playwright.config.ts) so a genuine
    // hang reports a clear "timed out waiting for X" instead of a blunt kill. Windows/macOS hosted runners
    // are slower and noisier than Linux, so they get a wider budget — widened again after a repeat: 2026-08-16
    // 07:22 UTC, agent-composer.spec.ts's connection.hello wait missed the prior 30s budget by ~300ms on
    // windows-latest, unrelated to the PR that surfaced it
    // (https://github.com/Kapps/weavie/actions/runs/31933442738/job/95132055144).
    const timeoutMs = process.platform === "linux" ? 15_000 : 45_000;
    return new Promise<MessageEnvelope>((resolve, reject) => {
      const waiter: MessageWaiter = {
        selector,
        after,
        resolve,
        reject,
        timer: setTimeout(() => {
          this.waiters.splice(this.waiters.indexOf(waiter), 1);
          reject(
            new Error(
              `timed out waiting for ${selector.scope} ${selector.kind} ${selector.feature}.${selector.name}`,
            ),
          );
        }, timeoutMs),
      };
      this.waiters.push(waiter);
    });
  }

  private hello() {
    return {
      device: { id: "mock-device", name: "mock-host" },
      hostIncarnation: "mock-host",
      buildNumber: this.buildNumber,
      sessions: this.sessions,
      layout: DEFAULT_LAYOUT,
      home: {
        workspace: this.workspace,
        remoteAgents: this.remoteAgents(),
        rail: {
          lastLocation: "local",
          selected: null,
          panelPinned: false,
          panelWidth: 300,
          parkedCollapsed: true,
          fullscreenWidth: 1200,
          peekWidth: 0,
        },
        search: {
          options: {
            caseSensitive: false,
            wholeWord: false,
            regex: false,
            excludeGitignored: true,
            include: "",
            exclude: "",
          },
          recentTerms: [],
        },
        reviewOverview: { collapsed: [] },
        deviceSettings: this.deviceSettings,
      },
      repos: [],
      knownRepos: [{ repo: "/workspace", label: "workspace" }],
      sourceLinkHosts: [],
      agentDefaults: MOCK_AGENT_DEFAULTS,
      commandUsage: { enabled: true, halfLifeMilliseconds: 604800000, entries: [] },
      commandCatalog: this.commandCatalog,
    };
  }

  private async serveStatic(
    rawUrl: string,
    res: import("node:http").ServerResponse,
  ): Promise<void> {
    const request = new URL(rawUrl, this.url);
    const pathname = request.pathname;
    if (pathname === "/weavie-agent-history") {
      await this.streamAgentHistory(request, res);
      return;
    }
    if (pathname.startsWith("/weavie-media/")) {
      const session = request.searchParams.get("session") ?? "";
      const path = request.searchParams.get("path") ?? "";
      const routeMatches = pathname === `/weavie-media/${encodeURIComponent(basename(path))}`;
      const body = routeMatches ? this.media.get(JSON.stringify([session, path])) : undefined;
      const status = body === undefined ? 404 : 200;
      this.mediaRequests.push({ session, path, status });
      res
        .writeHead(status, { "content-type": "image/png", "access-control-allow-origin": "*" })
        .end(body ?? "not found");
      return;
    }

    // A runner serves each workspace's page under `/w/<id>/`.
    const relative = pathname.replace(/^\/(w\/[^/]+\/)?/, "") || "index.html";
    const resolved = normalize(join(this.distDir, relative));
    if (!resolved.startsWith(normalize(this.distDir))) {
      res.writeHead(403).end("forbidden");
      return;
    }
    try {
      if (relative === "index.html" || relative === "welcome.html") {
        const html = await readFile(resolved, "utf8");
        res
          .writeHead(200, { "content-type": "text/html; charset=utf-8" })
          .end(injectBootstrap(html));
        return;
      }
      const body = await readFile(resolved);
      res
        .writeHead(200, { "content-type": MIME[extname(resolved)] ?? "application/octet-stream" })
        .end(body);
    } catch {
      res.writeHead(404).end("not found");
    }
  }
}

function validEnvelope(value: MessageEnvelope): boolean {
  return (
    (value.scope === "host" || value.scope === "session") &&
    ["event", "request", "response", "cancel"].includes(value.kind) &&
    typeof value.feature === "string" &&
    typeof value.name === "string" &&
    (value.scope === "session") === (value.session !== null)
  );
}

function matches(message: MessageEnvelope, selector: MessageSelector): boolean {
  return (
    message.scope === selector.scope &&
    message.kind === selector.kind &&
    message.feature === selector.feature &&
    message.name === selector.name &&
    (selector.requestId === undefined || message.requestId === selector.requestId) &&
    sameAddress(message.session, selector.session)
  );
}

function sameAddress(left: SessionAddress | null, right: SessionAddress | null): boolean {
  return left === null || right === null
    ? left === right
    : left.slot === right.slot && left.incarnation === right.incarnation;
}

const FONT_SPEC = { family: '"Go Mono", monospace', size: 13, weight: "normal" };
export function mockEditorOptions(overrides: Partial<EditorOptionsSpec>): EditorOptionsSpec {
  return { ...DEFAULT_EDITOR_OPTIONS, gitBlame: "off", spellCheck: false, ...overrides };
}
/** The device setting groups a mock host starts with, by hello name. */
export const MOCK_DEVICE_SETTINGS: Record<string, unknown> = {
  fonts: {
    editor: FONT_SPEC,
    terminal: FONT_SPEC,
    interface: '"Sora", system-ui, sans-serif',
    interfaceSize: 13,
    prose: '"Sora", system-ui, sans-serif',
  },
  notifications: {
    sounds: true,
    os: true,
    volume: 70,
    soundPack: "weavie",
    gates: { turnComplete: true, needsInput: true, failed: true },
  },
  // Git and spelling use real Core services in functional tests; this transport-only host serves neither.
  editorOptions: mockEditorOptions({}),
  theme: { mode: "system", light: { id: "weavie-light" }, dark: { id: "weavie-dark" } },
  motion: { motion: "system" },
  agentDisplay: {
    replyStartOffset: 0.5,
    thoughtDisplay: "collapsed",
    progressDisplay: "all",
    foldWorkflowStages: true,
    tableView: "reading",
    findingPreviewLines: 1,
    findingCollapseOtherPoints: true,
    playbackWordsPerMinute: 600,
  },
};
const BOOTSTRAP_GLOBALS: Record<string, unknown> = {
  __WEAVIE_FONTS__: MOCK_DEVICE_SETTINGS.fonts,
  __WEAVIE_NOTIFICATIONS__: MOCK_DEVICE_SETTINGS.notifications,
  __WEAVIE_EDITOR_OPTIONS__: MOCK_DEVICE_SETTINGS.editorOptions,
  __WEAVIE_THEME__: MOCK_DEVICE_SETTINGS.theme,
  __WEAVIE_MOTION__: MOCK_DEVICE_SETTINGS.motion,
  __WEAVIE_AGENT_DISPLAY__: MOCK_DEVICE_SETTINGS.agentDisplay,
  __WEAVIE_COMMANDS__: [],
  __WEAVIE_KEYBINDINGS__: [],
  __WEAVIE_AGENT__: MOCK_AGENT_DEFAULTS,
};

function injectBootstrap(html: string): string {
  const script = `<script>${Object.entries(BOOTSTRAP_GLOBALS)
    .map(([name, value]) => `window.${name}=${JSON.stringify(value)};`)
    .join("")}</script>`;
  return html.includes("<head>") ? html.replace("<head>", `<head>${script}`) : script + html;
}
