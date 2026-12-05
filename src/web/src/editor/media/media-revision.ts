import { createSignal, type Signal } from "solid-js";
import { registerSessionFeature } from "../../bridge";
import { openTabsFor, tabOwnerFor } from "../session-store";
import type { TabOwner } from "../tab-owner";
import { mediaTypeOf } from "./media-types";

// A browser redraws an image it holds for a URL without asking the host. A tab's URL is new to the page each
// time the tab opens and each time its file changes, and until then stays the same across remounts.
let issued = 0;

/** A revision no media URL on this page has carried. */
export const nextMediaRevision = (): number => ++issued;

const revisions = new WeakMap<TabOwner, Signal<number>>();

/** The revision `tab`'s media URL carries. */
export function mediaRevision(tab: TabOwner): number {
  let revision = revisions.get(tab);
  if (revision === undefined) {
    revision = createSignal(nextMediaRevision());
    revisions.set(tab, revision);
  }
  return revision[0]();
}

registerSessionFeature((session) => {
  const files = session.feature("files");
  const renew = (paths: string[]): void => {
    for (const path of paths) {
      const tab = mediaTypeOf(path) === null ? undefined : tabOwnerFor(session, path);
      if (tab !== undefined) revisions.get(tab)?.[1](nextMediaRevision());
    }
  };
  const offChanged = files.on<{ changes: { path: string; kind: string }[] }>(
    "changed",
    ({ changes }) =>
      renew(changes.filter((change) => change.kind !== "deleted").map((change) => change.path)),
  );
  // The host sends the workspace on every sync, and a tab held across a reconnect may have missed changes.
  const offWorkspace = files.on("workspace", () =>
    renew(openTabsFor(session).map((entry) => entry.path)),
  );
  return () => {
    offWorkspace();
    offChanged();
  };
});
