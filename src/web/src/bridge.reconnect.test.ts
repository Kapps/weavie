import { afterEach, beforeAll, beforeEach, expect, it, vi } from "vitest";
import type { HostHello } from "./messaging/host-connection";
import {
  decodeWebSocketMessage,
  encodeWebSocketMessage,
  initWebSocketCodec,
  WEBSOCKET_PING,
} from "./messaging/websocket-codec";

const page = Object.assign(new EventTarget(), { hidden: false });
vi.stubGlobal(
  "window",
  Object.assign(new EventTarget(), { location: new URL("http://page.test/") }),
);
vi.stubGlobal("document", page);
const {
  connectBackend,
  disconnectBackend,
  backendPhase,
  backendSettled,
  hostConnection,
  recheckBackend,
} = await import("./bridge");
const id = "remote:devbox";
const address = "http://devbox/?token=t";
const sockets: Socket[] = [];

class Socket {
  static readonly CONNECTING = 0;
  static readonly OPEN = 1;
  static readonly CLOSING = 2;
  static readonly CLOSED = 3;
  readyState = Socket.CONNECTING;
  bufferedAmount = 0;
  pings = 0;
  onopen!: () => void;
  onclose!: (event: { code: number; reason: string }) => void;
  onmessage!: (event: { data: ArrayBuffer }) => void;

  constructor() {
    sockets.push(this);
  }

  open(): void {
    this.readyState = Socket.OPEN;
    this.onopen();
  }

  send(data: Uint8Array): void {
    expect(decodeWebSocketMessage(data)).toBe(WEBSOCKET_PING);
    this.pings++;
  }

  echo(): void {
    this.onmessage({ data: encodeWebSocketMessage(WEBSOCKET_PING).buffer });
  }

  close(): void {
    this.readyState = Socket.CLOSED;
  }

  drop(): void {
    this.close();
    this.onclose({ code: 1006, reason: "" });
  }
}

const online = () => window.dispatchEvent(new Event("online"));
const tick = (ms: number) => vi.advanceTimersByTimeAsync(ms);
function hide(hidden: boolean): void {
  page.hidden = hidden;
  page.dispatchEvent(new Event("visibilitychange"));
}

beforeAll(() => {
  vi.stubGlobal("WebSocket", Socket);
  return initWebSocketCodec();
});
beforeEach(() => {
  vi.useFakeTimers();
  page.hidden = false;
  sockets.length = 0;
});
afterEach(() => {
  disconnectBackend(id);
  vi.useRealTimers();
  vi.restoreAllMocks();
});

function start(resolve: (signal: AbortSignal) => Promise<string>) {
  connectBackend(id, "devbox", resolve);
  const hello = Promise.withResolvers<HostHello>();
  vi.spyOn(hostConnection(id)!, "connect").mockReturnValue(hello.promise);
  return () => hello.resolve({} as HostHello);
}

async function opening() {
  const answer = start(async () => address);
  await tick(0);
  return { socket: sockets[0]!, answer };
}

async function connected() {
  const { socket, answer } = await opening();
  socket.open();
  answer();
  await tick(0);
  socket.echo();
  return socket;
}

it("reuses a pending ping and retries once at three seconds despite repeated signals", async () => {
  const socket = await connected();
  await tick(10_000);
  online();
  await tick(2_000);
  online();
  await tick(999);
  expect(socket.pings).toBe(2);
  expect(sockets).toHaveLength(1);
  await tick(1);
  expect(socket.readyState).toBe(Socket.CLOSED);
  expect(sockets).toHaveLength(2);
  socket.drop();
  socket.echo();
  sockets[1]!.drop();
  await tick(499);
  expect(sockets).toHaveLength(2);
  await tick(1);
  expect(sockets).toHaveLength(3);
});

it("keeps a link that echoes during grace and resumes the ordinary heartbeat", async () => {
  const socket = await connected();
  online();
  await tick(2_999);
  socket.echo();
  await tick(7_001);
  expect(socket.pings).toBe(3);
  expect(sockets).toHaveLength(1);
});

it.each([0, 2_000, 3_000])("respects upload data queued at %i ms", async (time) => {
  const socket = await connected();
  if (time === 0) socket.bufferedAmount = 100;
  online();
  if (time !== 0) await tick(time - 1);
  socket.bufferedAmount = time === 0 ? 0 : 100;
  await tick(1);
  socket.bufferedAmount = 0;
  await tick(3_000);
  expect(sockets).toHaveLength(1);
  socket.echo();
});

it("gives a draining upload the ordinary heartbeat interval", async () => {
  const socket = await connected();
  socket.bufferedAmount = 100;
  online();
  socket.bufferedAmount = 50;
  await tick(11_500);
  expect(sockets).toHaveLength(1);
  socket.echo();
});

it("aborts a stalled lookup and ignores its late result", async () => {
  const first = Promise.withResolvers<string>();
  const resolve = vi.fn(async (_signal: AbortSignal) => address).mockReturnValueOnce(first.promise);
  connectBackend(id, "devbox", resolve);
  online();
  await tick(3_000);
  expect(resolve).toHaveBeenCalledTimes(2);
  expect(resolve.mock.calls[0]![0].aborted).toBe(true);
  first.resolve(address);
  await tick(0);
  expect(sockets).toHaveLength(1);
});

it("cancels the short deadline when lookup, open or hello advances", async () => {
  const lookup = Promise.withResolvers<string>();
  const answer = start(() => lookup.promise);
  online();
  lookup.resolve(address);
  await tick(3_000);
  const socket = sockets[0]!;
  online();
  socket.open();
  await tick(3_000);
  online();
  answer();
  await tick(3_000);
  expect(socket.pings).toBe(1);
  expect(sockets).toHaveLength(1);
  expect(backendPhase(id)).toBe("online");
});

it("retries a stalled open without waiting for the original deadline", async () => {
  const { socket } = await opening();
  online();
  await tick(3_000);
  expect(sockets).toHaveLength(2);
  socket.open();
  expect(hostConnection(id)!.connect).not.toHaveBeenCalled();
});

it("keeps the original hello deadline when the socket answers a probe", async () => {
  const { socket } = await opening();
  socket.open();
  online();
  await tick(2_500);
  socket.echo();
  await tick(27_499);
  expect(backendPhase(id)).toBe("connecting");
  await tick(1);
  expect(backendPhase(id)).toBe("reconnecting");
});

it("honors an earlier deadline and skips backoff during recovery", async () => {
  await opening();
  await tick(29_000);
  online();
  await tick(1_000);
  expect(sockets).toHaveLength(2);
});

it("starts a pending retry immediately and cancels the old retry timer", async () => {
  const socket = await connected();
  socket.drop();
  online();
  await tick(0);
  expect(sockets).toHaveLength(2);
  await tick(500);
  expect(sockets).toHaveLength(2);
});

it("only accelerates on return from a long sleep with no recent progress", async () => {
  const socket = await connected();
  hide(true);
  await tick(9_999);
  hide(false);
  await tick(3_000);
  expect(sockets).toHaveLength(1);
  socket.echo();
  hide(true);
  await tick(10_000);
  socket.echo();
  hide(false);
  await tick(3_000);
  expect(sockets).toHaveLength(1);
  socket.echo();
  hide(true);
  await tick(10_000);
  expect(sockets).toHaveLength(1);
  hide(false);
  await tick(3_000);
  expect(sockets).toHaveLength(2);
});

it("keeps normal detection and backoff without a recovery signal", async () => {
  await connected();
  await tick(21_499);
  expect(sockets).toHaveLength(1);
  await tick(1);
  expect(sockets).toHaveLength(2);
});

const stalledLookup = () => vi.fn(() => new Promise<string>(() => {}));

it("treats an unanswered retry during a long absence as continued silence", async () => {
  const lookup = stalledLookup();
  start(lookup);
  hide(true);
  await tick(35_000);
  expect(lookup).toHaveBeenCalledTimes(2);
  hide(false);
  await tick(2_999);
  expect(lookup).toHaveBeenCalledTimes(2);
  await tick(1);
  expect(lookup).toHaveBeenCalledTimes(3);
});

it("remembers real progress on the previous attempt while hidden", async () => {
  const first = Promise.withResolvers<string>();
  const lookup = stalledLookup().mockReturnValueOnce(first.promise);
  start(lookup);
  hide(true);
  await tick(10_000);
  first.resolve(address);
  await tick(0);
  sockets[0]!.drop();
  await tick(500);
  hide(false);
  await tick(3_000);
  expect(lookup).toHaveBeenCalledTimes(2);
});

it.each([
  "online",
  "visible",
])("replaces a silent close exactly once on a second %s signal", async (signal) => {
  const socket = await connected();
  if (signal === "visible") hide(true);
  online();
  await tick(100);
  socket.close();
  if (signal === "visible") hide(false);
  else online();
  await tick(0);
  expect(sockets).toHaveLength(2);
  await tick(3_000);
  expect(sockets).toHaveLength(2);
});

it("replaces a silently closed socket even when its upload queue cannot drain", async () => {
  const socket = await connected();
  socket.bufferedAmount = 100;
  online();
  socket.close();
  await tick(2_000);
  expect(sockets).toHaveLength(2);
});

it("retires both deadlines when the user removes a backend during recovery", async () => {
  await connected();
  online();
  disconnectBackend(id);
  await tick(30_000);
  expect(vi.getTimerCount()).toBe(0);
  expect(sockets).toHaveLength(1);
});

it("waits without retrying while a machine has no folder for the workspace, until one is picked", async () => {
  let opened: string | null = null;
  const lookup = vi.fn(async () => opened);
  connectBackend(id, "devbox", lookup);
  await backendSettled(id);
  expect(backendPhase(id)).toBe("unopened");
  await tick(30_000);
  expect(lookup).toHaveBeenCalledOnce();

  opened = address;
  recheckBackend(id);
  expect(backendPhase(id)).toBe("connecting");
  await tick(0);
  expect(sockets).toHaveLength(1);
});
