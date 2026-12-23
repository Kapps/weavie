import { createSignal } from "solid-js";
import type { ClientSession } from "../../bridge";
import { dispatchCommandInSession } from "../../commands/registry";
import { CommandIds, type CommandResult } from "../../commands/types";
import { createSessionOwnedResource } from "../../messaging/session-owned-state";

/** How the checkout stands against its open pull request, as the host last checked. */
export interface PullRequestSync {
  /** The commit checked out. */
  revision: string | null;
  head: string | null;
  standing: {
    behind: number;
    own: number;
    forcePushed: boolean;
    outOfDate: boolean;
    canPull: boolean;
  } | null;
  error: string | null;
  /** How many checks in a row have failed. */
  failures: number;
}

/** How the last fetch of the branch a review compares with went. */
export interface ReviewBaseFetch {
  target: string;
  fetch: "fetching" | "fetched" | "failed";
  error: string | null;
}

/** What the bars over a review say, each null when it has nothing to. */
export interface ReviewNotices {
  pull: { text: string; canPull: boolean } | null;
  failure: { reason: string; checking: boolean } | null;
}

/** What a session knows about its remote, and which notices the user closed: a pull request head, or a failing check. */
export interface ReviewRemote {
  sync: PullRequestSync | null;
  base: ReviewBaseFetch | null;
  /** The user asked for another check of the pull request, and it hasn't answered. */
  rechecking: boolean;
  closed: ReadonlySet<string>;
}

const SYNC = "sync";
const BASE = "base";

const commits = (count: number, kind: string): string =>
  `${count} ${kind} commit${count === 1 ? "" : "s"}`;

const without = (closed: ReadonlySet<string>, key: string): ReadonlySet<string> =>
  new Set([...closed].filter((other) => other !== key));

/** Takes the host's answer; a check that works again brings its bar back for the next failure. */
export const receiveSync = (remote: ReviewRemote, sync: PullRequestSync): ReviewRemote => ({
  ...remote,
  sync,
  rechecking: false,
  closed: sync.error === null ? without(remote.closed, SYNC) : remote.closed,
});

/** Takes the base's fetch; one under way keeps saying why the last failed. */
export const receiveBase = (remote: ReviewRemote, base: ReviewBaseFetch): ReviewRemote => ({
  ...remote,
  base:
    base.fetch === "fetching" && remote.base?.target === base.target
      ? { ...base, error: remote.base.error }
      : base,
  closed: base.fetch === "fetched" ? without(remote.closed, BASE) : remote.closed,
});

const failing = ({ sync, base, closed }: ReviewRemote, target: string | null) => ({
  sync: closed.has(SYNC) ? null : (sync?.error ?? null),
  base: closed.has(BASE) || base?.target !== target ? null : (base?.error ?? null),
});

/** What to say over a review that compares with `target`, or null for one that compares with nothing. */
export function noticesOf(remote: ReviewRemote, target: string | null): ReviewNotices {
  const { sync, base, closed } = remote;
  const standing = sync?.standing ?? null;
  const errors = failing(remote, target);
  const reasons = [...new Set([errors.sync, errors.base].filter((error) => error !== null))];
  return {
    pull:
      standing === null || !standing.outOfDate || closed.has(sync!.head!)
        ? null
        : {
            canPull: standing.canPull,
            text: [
              standing.forcePushed ? "Force-pushed" : commits(standing.behind, "new"),
              ...(standing.own > 0 ? [commits(standing.own, "local")] : []),
            ].join(" · "),
          },
    failure:
      reasons.length === 0
        ? null
        : {
            reason: reasons.join(" · "),
            checking:
              (errors.sync !== null && remote.rechecking) ||
              (errors.base !== null && base?.fetch === "fetching"),
          },
  };
}

/** `remote` with the notice of that kind closed until there is something new to say. */
export function closeNotice(
  remote: ReviewRemote,
  target: string | null,
  kind: keyof ReviewNotices,
): ReviewRemote {
  const errors = failing(remote, target);
  const keys =
    kind === "pull"
      ? [remote.sync!.head!]
      : [errors.sync === null ? [] : SYNC, errors.base === null ? [] : BASE].flat();
  return { ...remote, closed: new Set([...remote.closed, ...keys]) };
}

const remotes = createSessionOwnedResource(
  (session) => {
    const [read, write] = createSignal<ReviewRemote>({
      sync: null,
      base: null,
      rechecking: false,
      closed: new Set(),
    });
    const stopSync = session
      .feature("pullRequests")
      .on<PullRequestSync>("sync", (sync) => void write((remote) => receiveSync(remote, sync)));
    const stopBase = session
      .feature("review")
      .on<ReviewBaseFetch>("base", (base) => void write((remote) => receiveBase(remote, base)));
    return {
      read,
      write,
      stop: () => {
        stopSync();
        stopBase();
      },
    };
  },
  (_session, { stop }) => stop(),
);

export const reviewRemote = (session: ClientSession): ReviewRemote | null =>
  remotes.get(session)?.read() ?? null;

export const dismissNotice = (
  session: ClientSession,
  target: string | null,
  kind: keyof ReviewNotices,
): void => void remotes.get(session)?.write((remote) => closeNotice(remote, target, kind));

/** Asks again for whatever the failure bar says couldn't be checked. */
export function retryChecks(session: ClientSession, target: string | null): void {
  const state = remotes.get(session);
  if (state === undefined) return;
  const errors = failing(state.read(), target);
  if (errors.sync !== null) {
    state.write((remote) => ({ ...remote, rechecking: true }));
    session.feature("pullRequests").publish("refresh", {});
  }
  // The bar shows how it goes.
  if (errors.base !== null) void dispatchCommandInSession(session, CommandIds.reviewFetchBase);
}

/** Brings the session's branch to the pull request head on screen, saving its open edits first so none is missed. */
export async function pullPullRequest(
  session: ClientSession,
  saveEdits: (session: ClientSession) => Promise<void>,
): Promise<boolean> {
  const head = reviewRemote(session)?.sync?.head ?? null;
  if (head === null) return false;
  await saveEdits(session);
  const result = await session
    .feature("pullRequests")
    .request<CommandResult, { head: string }>("pull", { head });
  if (!result.ok) throw new Error(result.error);
  return true;
}
