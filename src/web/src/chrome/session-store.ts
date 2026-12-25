import { createEffect, createMemo, createSignal } from "solid-js";
import {
  backendName,
  backendPhase,
  type ClientSession,
  connectedBackends,
  isSelected,
  onBackendDisconnected,
  onBackendPhase,
  onSelectedSession,
  registerHostFeature,
  registerSessionFeature,
  remoteBackendId,
  type SessionChip,
  type SessionRun,
  type SessionRunProgress,
  type SessionStatusName,
} from "../bridge";
import type { CommandContext } from "../commands/registry";
import { whileOnScreen } from "../messaging/on-screen";
import { clearSlotDrafts } from "../messaging/session-drafts";
import { machineHue, remoteMachines } from "./machines";
import { windowFocused } from "./window-state";

// The rail shows every session on every connected backend. Each connection publishes its catalog,
// kept by host while each loaded entry points at an exact ClientSession.

/** One rail chip plus which backend (location) it lives on. */
export interface RailSession extends SessionChip {
  /** The exact live owner; null for a dormant catalog slot. */
  owner: ClientSession | null;
  backendId: string;
  /** The backend's display name: what the picker calls the page's own machine, else the registered agent name. */
  locationName: string;
  isLocal: boolean;
  /** A host op (delete / load / unload) is in flight against this session — its chip shows a spinner. */
  pending: boolean;
  /** The backend's link is down (socket opening/retrying) — the session can't be reached right now. */
  offline: boolean;
  /** Whether this exact client session is selected. */
  active: boolean;
}

/** A remote agent and its sessions, for the cloud panel. Offline = registered but not currently connected. */
export interface RemoteAgentRow {
  backendId: string;
  name: string;
  hue: number;
  connected: boolean;
}

interface BackendSession extends SessionChip {
  owner: ClientSession | null;
}

const [byBackend, setByBackend] = createSignal<Map<string, BackendSession[]>>(new Map());
const [pendingSelection, setPendingSelection] = createSignal<{
  backendId: string;
  id: string;
} | null>(null);

// True once any host has supplied its initial catalog. Distinguishes "no sessions yet, still booting" from
// "the host says there are none", which
// the reveal path needs: a launch that lands with zero loaded terminals (all-dormant restore, offline
// remote) must still bring the editor up rather than wait forever on a terminal frame that never comes.
const [sessionsReceived, setSessionsReceived] = createSignal(false);

export { sessionsReceived };

// Sessions with a host op (delete / load / unload) in flight, refcounted by `${backendId}:${id}` so
// overlapping ops don't clear the spinner early. The chip shows a spinner while its count is positive.
const [pendingSessions, setPendingSessions] = createSignal<Map<string, number>>(new Map());
const pendingKey = (backendId: string, id: string): string => `${backendId}:${id}`;
const adjustPending = (key: string, delta: number): void => {
  setPendingSessions((prev) => {
    const next = new Map(prev);
    const count = (next.get(key) ?? 0) + delta;
    if (count > 0) {
      next.set(key, count);
    } else {
      next.delete(key);
    }
    return next;
  });
};

/** Flag a session as pending (spinner on its chip) for the duration of a host command, cleared when it settles. */
export function trackSessionCommand<T>(
  backendId: string,
  id: string,
  run: () => Promise<T>,
): Promise<T> {
  const key = pendingKey(backendId, id);
  adjustPending(key, 1);
  return run().finally(() => adjustPending(key, -1));
}

registerHostFeature((connection) =>
  connection.onCatalog((catalog) => {
    setSessionsReceived(true);
    const pending = pendingSelection();
    if (
      pending?.backendId === connection.id &&
      !catalog.some((session) => session.id === pending.id)
    ) {
      setPendingSelection(null);
    }
    const live = new Set(catalog.map((entry) => entry.id));
    // A disconnect empties the catalog without any session having left the host.
    const departed =
      connection.currentHello === null
        ? []
        : (byBackend().get(connection.id) ?? []).filter((chip) => !live.has(chip.id));
    setByBackend((prev) => {
      const next = new Map(prev);
      // Activity and run arrive on each session's own feed, so they carry across catalog pushes by owner.
      const carried = new Map((prev.get(connection.id) ?? []).map((chip) => [chip.owner, chip]));
      next.set(
        connection.id,
        catalog.map((entry) => {
          const owner = entry.address === null ? null : (connection.session(entry.address) ?? null);
          return {
            owner,
            id: entry.id,
            label: entry.label,
            title: entry.title,
            branch: entry.branch,
            branchTitle: entry.branchTitle,
            loaded: entry.loaded,
            providerId: entry.providerId,
            agentSurface: entry.agentSurface,
            agentInputProtocol: entry.agentInputProtocol,
            status: entry.status,
            activity: owner === null ? null : (carried.get(owner)?.activity ?? null),
            run: owner === null ? null : (carried.get(owner)?.run ?? null),
            runProgress: owner === null ? null : (carried.get(owner)?.runProgress ?? null),
            workflowProblem: owner === null ? "" : (carried.get(owner)?.workflowProblem ?? ""),
            lastActiveAt: entry.lastActiveAt,
            unseen: entry.unseen,
            external: entry.external,
            reloadRequired: entry.reloadRequired,
            repo: entry.repo,
            repoLabel: entry.repoLabel,
          };
        }),
      );
      return next;
    });
    // After the rail has them gone: storage that refuses is reported without holding a deleted chip on screen.
    for (const chip of departed) {
      clearSlotDrafts(connection.id, chip.id);
    }
  }),
);

// Patches the chip `session` owns; a session with no chip yet (its catalog not arrived) is left alone.
const patchOwned = (session: ClientSession, patch: Partial<BackendSession>): void => {
  setByBackend((previous) => {
    const chips = previous.get(session.connection.id);
    if (chips === undefined) {
      return previous;
    }
    const next = new Map(previous);
    next.set(
      session.connection.id,
      chips.map((chip) => (chip.owner === session ? { ...chip, ...patch } : chip)),
    );
    return next;
  });
};

registerSessionFeature((session) => {
  const status = session.feature("status");
  const offStatus = status.on<{ status: SessionStatusName }>("changed", (message) =>
    patchOwned(session, { status: message.status }),
  );
  const offActivity = status.on<{ activity: string | null }>("activity", (message) =>
    patchOwned(session, { activity: message.activity }),
  );
  const offRun = status.on<{
    run: SessionRun | null;
    progress: SessionRunProgress | null;
    problem: string;
  }>("run", (message) =>
    patchOwned(session, {
      run: message.run,
      runProgress: message.progress,
      workflowProblem: message.problem,
    }),
  );
  return () => {
    offStatus();
    offActivity();
    offRun();
  };
});

onBackendDisconnected((backendId) => {
  setByBackend((prev) => {
    const next = new Map(prev);
    next.delete(backendId);
    return next;
  });
  if (pendingSelection()?.backendId === backendId) {
    setPendingSelection(null);
  }
});

// A backend whose link dropped can no longer commit an in-flight switch (the frame is gone and offline
// frames are never buffered), so the optimistic highlight snaps back instead of sticking forever.
onBackendPhase((backendId, phase) => {
  if (phase !== "online" && pendingSelection()?.backendId === backendId) {
    setPendingSelection(null);
  }
});

onSelectedSession(() => setPendingSelection(null));

const chipOf = (session: ClientSession): BackendSession | undefined =>
  byBackend()
    .get(session.connection.id)
    ?.find((chip) => chip.owner === session);

// The session the user is looking at is seen: its owner clears the host's flag for every client.
whileOnScreen((session) => {
  const unseen = createMemo(() => chipOf(session)?.unseen === true && windowFocused());
  createEffect(() => {
    if (unseen()) session.feature("attention").publish("seen", {});
  });
});

// Every backend's chips, local first. A chip is active only when its backend is the one driving the page,
// so a background backend never shows a second highlighted chip.
const merged = createMemo<RailSession[]>(() => {
  const pending = pendingSessions();
  // Only still-connected backends, so a disconnected remote's lingering chips leave the rail immediately.
  const connected = new Set(connectedBackends().map((b) => b.id));
  const out: RailSession[] = [];
  for (const [backendId, chips] of byBackend()) {
    if (!connected.has(backendId)) {
      continue;
    }
    const isLocal = backendId === "local";
    const offline = backendPhase(backendId) !== "online";
    const manyRepos = new Set(chips.map((chip) => chip.repo)).size > 1;
    for (const chip of chips) {
      const active = chip.owner !== null && isSelected(chip.owner);
      out.push({
        ...chip,
        backendId,
        isLocal,
        locationName: backendName(backendId),
        repoLabel: manyRepos ? chip.repoLabel : "",
        active,
        // The selected session reads seen at once rather than flashing Finished until the host clears it.
        unseen: chip.unseen && !active,
        pending: pending.has(pendingKey(backendId, chip.id)),
        offline,
      });
    }
  }
  return out;
});

/** The merged sessions across all connected backends (local + remotes). Drives terminals + the cloud panel. */
export const sessions = merged;

/** The session with `id` on `backendId`, or undefined when no connected backend carries it. */
export function findSession(backendId: string, id: string): RailSession | undefined {
  return merged().find((s) => s.backendId === backendId && s.id === id);
}

/**
 * Highlights a requested target while dirty editor state is flushed before selection commits. The returned
 * dispose drops that highlight once the switch settles — a switch that never commits (superseded, failed)
 * would otherwise leave the rail, and the cycling that steps from it, pointing at a session nobody is on.
 */
export function beginSessionSelection(backendId: string, id: string): () => void {
  const intent = { backendId, id };
  setPendingSelection(intent);
  return () => {
    if (pendingSelection() === intent) {
      setPendingSelection(null);
    }
  };
}

/**
 * Every session on every connected backend in rail order: loaded before parked, local before remote, each
 * backend's own catalog order within that. Remote sessions carry their agent's hue.
 */
export const railSessions = createMemo<RailSession[]>(() => {
  const pending = pendingSelection();
  const rank = (s: RailSession): number => (s.loaded ? 0 : 2) + (s.isLocal ? 0 : 1);
  return [...merged()]
    .sort((a, b) => rank(a) - rank(b))
    .map((s) => ({
      ...s,
      active:
        pending === null ? s.active : s.backendId === pending.backendId && s.id === pending.id,
    }));
});

/**
 * The rail chip a next/prev step over `list` (LOADED chips only) should land on for `delta` (±1, wrapping), or
 * null when there's nothing to move to. A step originates at the highlighted chip, else at the session on
 * screen — so a switch still in flight to a chip off this list (a dormant one loading) can't make the step a
 * no-op or send it backwards. With neither here — deleting the focused session leaves the page bound to a
 * backend with no docked chip — it recovers to the near end (first for next, last for prev).
 */
export function stepRailTarget(list: RailSession[], delta: number): RailSession | null {
  const active = list.findIndex((s) => s.active);
  const from =
    active >= 0 ? active : list.findIndex((s) => s.owner !== null && isSelected(s.owner));
  if (from >= 0) {
    return list.length < 2 ? null : (list[(from + delta + list.length) % list.length] ?? null);
  }
  return (delta < 0 ? list[list.length - 1] : list[0]) ?? null;
}

/** Every registered remote agent, for the cloud panel (connected first, offline faded). */
export const remoteAgentRows = createMemo<RemoteAgentRow[]>(() => {
  const remotes = connectedBackends().filter((b) => !b.isLocal);
  const connectedNames = new Set(remotes.map((b) => b.name));
  const online: RemoteAgentRow[] = remotes.map((b) => ({
    backendId: b.id,
    name: b.name,
    hue: machineHue(b.name),
    connected: true,
  }));
  const offline: RemoteAgentRow[] = remoteMachines()
    .filter((a) => !connectedNames.has(a.name))
    .map((a) => ({
      backendId: remoteBackendId(a.name),
      name: a.name,
      hue: machineHue(a.name),
      connected: false,
    }));
  return [...online, ...offline];
});

/** The session a command names in its arguments, or the one it ran in; undefined when that is no longer here. */
export function commandTarget(args: unknown, context: CommandContext): RailSession | undefined {
  const fields = args as { id?: string; backendId?: string } | undefined;
  const id = fields?.id ?? context.session?.address.slot;
  const backendId = fields?.backendId ?? context.session?.connection.id;
  return sessions().find((entry) => entry.id === id && entry.backendId === backendId);
}

/** The catalog state owned by this exact live session. */
export function sessionInfo(owner: ClientSession | null): RailSession | undefined {
  return owner === null ? undefined : sessions().find((session) => session.owner === owner);
}
