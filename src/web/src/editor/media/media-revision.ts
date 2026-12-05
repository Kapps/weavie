import { createSignal, type Signal } from "solid-js";
import { type ClientSession, registerSessionFeature } from "../../bridge";
import { createSessionOwnedState } from "../../messaging/session-owned-state";
import { normalizePath } from "../fs-path";
import { openTabsFor, tabOwnerFor } from "../session-store";
import type { TabOwner } from "../tab-owner";
import { mediaTypeOf } from "./media-types";

// A browser redraws an image it holds for a URL without asking the host. A tab's URL is new to the page each
// time the tab opens and each time its file changes, and until then stays the same across remounts.
let issued = 0;
const revisions = new WeakMap<TabOwner, Signal<number>>();

/** The revision `tab`'s media URL carries. */
export function mediaRevision(tab: TabOwner): number {
  let revision = revisions.get(tab);
  if (revision === undefined) {
    revision = createSignal(++issued);
    revisions.set(tab, revision);
  }
  return revision[0]();
}

// Media a document embeds keeps one revision per file until that file changes, so a rebuilt block or a
// reopened preview reuses the image the browser holds.
const embedded = createSessionOwnedState(() => ({
  byPath: new Map<string, number>(),
  retired: createSignal(undefined, { equals: false }),
}));

/** Looks up the revision of a file `session`'s documents embed; the call tracks any of them being retired. */
export function embeddedMediaRevisions(session: ClientSession): (path: string) => number {
  const state = embedded.get(session);
  state?.retired[0]();
  return (path) => {
    const key = normalizePath(path);
    const revision = state?.byPath.get(key) ?? ++issued;
    state?.byPath.set(key, revision);
    return revision;
  };
}

registerSessionFeature((session) => {
  const files = session.feature("files");
  const renew = (paths: string[]): void => {
    for (const path of paths) {
      const tab = mediaTypeOf(path) === null ? undefined : tabOwnerFor(session, path);
      if (tab !== undefined) revisions.get(tab)?.[1](++issued);
    }
  };
  // An embedded image follows every change, a deletion included; a tab reports its own file's deletion.
  const retire = (paths: string[] | undefined): void => {
    const state = embedded.get(session);
    const held = state?.byPath.size;
    if (paths === undefined) state?.byPath.clear();
    else for (const path of paths) state?.byPath.delete(normalizePath(path));
    if (state?.byPath.size !== held) state?.retired[1](undefined);
  };
  const offChanged = files.on<{ changes: { path: string; kind: string }[] }>(
    "changed",
    ({ changes }) => {
      renew(changes.filter((change) => change.kind !== "deleted").map((change) => change.path));
      retire(changes.map((change) => change.path));
    },
  );
  // The host sends the workspace on every sync, and a tab held across a reconnect may have missed changes.
  const offWorkspace = files.on("workspace", () => {
    renew(openTabsFor(session).map((entry) => entry.path));
    retire(undefined);
  });
  return () => {
    offWorkspace();
    offChanged();
  };
});
