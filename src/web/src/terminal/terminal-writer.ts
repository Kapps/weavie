import type { Terminal } from "@xterm/xterm";
import { base64ToBytes } from "./base64";

/** Replayed output the PTY painted at `columns`×`rows`. */
export interface SnapshotSegment {
  columns: number;
  rows: number;
  dataB64: string;
}

// CAN abandons a partial control sequence before RIS resets the screen, scrollback and modes.
const RESET = new Uint8Array([0x18, 0x1b, 0x63]);

/** The one path a pane's bytes take into its xterm, ordering live output around replays. */
export interface TerminalWriter {
  /** A replay is being applied: the terminal holds a PTY size, not the pane's. */
  readonly replaying: boolean;
  /** Replayed bytes are being parsed, so the device-query answers they provoke are history. */
  readonly parsingReplay: boolean;
  live(data: Uint8Array | string): void;
  replay(segments: readonly SnapshotSegment[]): void;
  reset(): void;
}

/**
 * Resets the terminal for each replay and parses every segment at the size the PTY painted it, resizing between
 * completed writes, outside xterm's write pipeline. Live output waits behind the replay; `settle` runs after it.
 */
export function createTerminalWriter(term: Terminal, settle: () => void): TerminalWriter {
  let held: (Uint8Array | string)[] | null = null;
  let generation = 0;
  let parsing = false;
  const written = (data: Uint8Array): Promise<void> =>
    new Promise((resolve) => term.write(data, resolve));
  const apply = async (segments: readonly SnapshotSegment[], run: number): Promise<void> => {
    try {
      await written(RESET);
      for (const segment of segments) {
        if (run !== generation) return;
        parsing = true;
        term.resize(segment.columns, segment.rows);
        await written(base64ToBytes(segment.dataB64));
      }
    } finally {
      // However the replay ends, its live output is released.
      if (run === generation) {
        parsing = false;
        const live = held ?? [];
        held = null;
        for (const data of live) term.write(data);
        settle();
      }
    }
  };
  return {
    get replaying() {
      return held !== null;
    },
    get parsingReplay() {
      return parsing;
    },
    live(data) {
      if (held === null) term.write(data);
      else held.push(data);
    },
    replay(segments) {
      held = [];
      void apply(segments, ++generation);
    },
    reset() {
      const run = ++generation;
      held = null;
      term.write(RESET, () => {
        if (run === generation) parsing = false;
      });
    },
  };
}
