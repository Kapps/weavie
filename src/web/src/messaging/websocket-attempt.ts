import { encodeWebSocketMessage, WEBSOCKET_PING } from "./websocket-codec";

const ESTABLISH_MS = 30_000;
const HEARTBEAT_MS = 10_000;
const RECOVERY_MS = 2_000;
const GRACE_MS = 1_000;

interface Ping {
  readonly behindUpload: boolean;
  buffered: number;
  grace: boolean;
}

/** Owns the deadlines for one connection, from endpoint lookup through its last ping. */
export class WebSocketAttempt {
  readonly abort = new AbortController();
  socket: WebSocket | null = null;
  private established = false;
  private ping: Ping | null = null;
  private lastProgress = Date.now();
  private watchdog: ReturnType<typeof setTimeout>;
  private recovery: ReturnType<typeof setTimeout> | undefined;

  constructor(private readonly lose: (attempt: WebSocketAttempt, reason: string) => void) {
    this.watchdog = setTimeout(() => this.lose(this, "didn't connect in time"), ESTABLISH_MS);
  }

  get recovering(): boolean {
    return this.recovery !== undefined;
  }

  get closed(): boolean {
    const state = this.socket?.readyState;
    return state === WebSocket.CLOSING || state === WebSocket.CLOSED;
  }

  progress(): void {
    this.lastProgress = Date.now();
    clearTimeout(this.recovery);
    this.recovery = undefined;
  }

  helloAnswered(): void {
    this.progress();
    this.established = true;
    // A ping sent during hello can still be awaiting its echo.
    if (this.ping === null) this.probe();
    else this.watchHeartbeat(HEARTBEAT_MS);
  }

  pong(): void {
    this.ping = null;
    this.progress();
  }

  end(): void {
    clearTimeout(this.watchdog);
    clearTimeout(this.recovery);
    this.abort.abort();
    this.socket?.close();
  }

  visible(hiddenSince: number): void {
    if (Date.now() - Math.max(hiddenSince, this.lastProgress) >= HEARTBEAT_MS) {
      this.recheck();
    } else if (this.established && this.ping === null) {
      this.probe();
    }
  }

  // A recovery check can shorten an existing deadline, never postpone it.
  recheck(): void {
    if (this.recovering) return;
    this.recovery = setTimeout(() => this.checkRecovery(false), RECOVERY_MS);
    this.probe();
  }

  private checkRecovery(grace: boolean): void {
    if (this.closed) {
      this.lose(this, "found closed");
    } else if (this.ping?.behindUpload || this.socket?.bufferedAmount) {
      this.recovery = undefined;
    } else if (!grace) {
      this.recovery = setTimeout(() => this.checkRecovery(true), GRACE_MS);
    } else {
      this.lose(this, "no progress after network recovery");
    }
  }

  private probe(): void {
    const socket = this.socket;
    if (this.closed) {
      this.lose(this, "found closed");
    } else if (socket?.readyState === WebSocket.OPEN && this.ping === null) {
      const behindUpload = socket.bufferedAmount > 0;
      socket.send(encodeWebSocketMessage(WEBSOCKET_PING));
      this.ping = { behindUpload, buffered: socket.bufferedAmount, grace: false };
      if (this.established) this.watchHeartbeat(HEARTBEAT_MS);
    }
  }

  private watchHeartbeat(delay: number): void {
    clearTimeout(this.watchdog);
    this.watchdog = setTimeout(() => this.beat(), delay);
  }

  private beat(): void {
    const socket = this.socket;
    const ping = this.ping;
    if (socket?.readyState !== WebSocket.OPEN || ping === null) {
      this.probe();
      return;
    }
    const uploading = socket.bufferedAmount > 0 && socket.bufferedAmount < ping.buffered;
    ping.buffered = socket.bufferedAmount;
    if (uploading) {
      this.watchHeartbeat(HEARTBEAT_MS);
    } else if (!ping.grace) {
      // After sleep a delayed timer can run ahead of an echo already queued for delivery.
      ping.grace = true;
      this.watchHeartbeat(GRACE_MS);
    } else {
      this.lose(this, "stopped answering");
    }
  }
}
