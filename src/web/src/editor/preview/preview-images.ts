import { createSignal, untrack } from "solid-js";
import { type ClientSession, mediaResourceUrl, registerSessionFeature } from "../../bridge";
import { fileIndexFor } from "../../files/session-file-index";
import { createSessionOwnedState } from "../../messaging/session-owned-state";
import { normalizePath } from "../fs-path";
import { nextMediaRevision } from "../media/media-revision";
import { isWorkspaceAddress, workspaceImagePath } from "./image-address";

// A file keeps one media URL per session until it changes, so a block rebuilt or a preview reopened reuses
// the image the browser holds. `changed` fires once the revisions it retires are gone.
const revisions = createSessionOwnedState(() => ({
  byPath: new Map<string, number>(),
  changed: createSignal(undefined, { equals: false }),
}));

registerSessionFeature((session) => {
  const files = session.feature("files");
  const retire = (paths: string[] | "all"): void => {
    const state = revisions.get(session);
    if (state === undefined) return;
    let retired = paths === "all";
    if (paths === "all") state.byPath.clear();
    else for (const path of paths) retired = state.byPath.delete(normalizePath(path)) || retired;
    if (retired) state.changed[1](undefined);
  };
  const offChanged = files.on<{ changes: { path: string }[] }>("changed", ({ changes }) =>
    retire(changes.map((change) => change.path)),
  );
  // The host sends the workspace on every sync, and a preview held across a reconnect may have missed changes.
  const offWorkspace = files.on("workspace", () => retire("all"));
  return () => {
    offWorkspace();
    offChanged();
  };
});

const ADDRESSED = "img, video, source";
// `src` and `poster` are one address; `srcset` is a list of `address descriptor`, split by a comma that a
// space follows or a descriptor precedes.
const one = (value: string): string[][] => [[value.trim()]];
const CANDIDATES: Record<string, (value: string) => string[][]> = {
  src: one,
  poster: one,
  srcset: (value) =>
    value.split(/,\s+|(?<=\s\S+),/).map((candidate) => candidate.trim().split(/\s+/)),
};

/** Loads the media a previewed document addresses by workspace path from its session's media route. */
export class PreviewImages {
  private readonly written = new WeakMap<Element, [name: string, candidates: string[][]][]>();

  constructor(
    private readonly session: () => ClientSession,
    private readonly documentPath: () => string,
  ) {}

  /** Takes over the workspace addresses under a sanitized `root` before the page can load them as its own. */
  adopt(root: ParentNode): void {
    for (const element of root.querySelectorAll(ADDRESSED)) {
      const written = Object.entries(CANDIDATES).flatMap(([name, parse]) => {
        const candidates = parse(element.getAttribute(name) ?? "");
        return candidates.some(([address = ""]) => address !== "" && isWorkspaceAddress(address))
          ? [[name, candidates] as [string, string[][]]]
          : [];
      });
      if (written.length > 0) this.written.set(element, written);
    }
    untrack(() => this.refresh(root));
  }

  /** Points every adopted element under `root` at its file as the session serves it now. */
  refresh(root: ParentNode): void {
    const session = this.session();
    const documentPath = this.documentPath();
    const workspace = fileIndexFor(session).root;
    const state = revisions.get(session);
    state?.changed[0]();
    const url = (address: string): string | null => {
      if (!isWorkspaceAddress(address)) return address;
      const path = workspaceImagePath(address, documentPath, workspace);
      if (path === null || state === undefined) return null;
      const key = normalizePath(path);
      const revision = state.byPath.get(key) ?? nextMediaRevision();
      state.byPath.set(key, revision);
      return mediaResourceUrl(session, path, revision);
    };
    for (const element of root.querySelectorAll(ADDRESSED)) {
      for (const [name, candidates] of this.written.get(element) ?? []) {
        const located = candidates.map(([address = "", ...descriptor]) => {
          const target = url(address);
          return target === null ? null : [target, ...descriptor].join(" ");
        });
        if (located.includes(null)) element.removeAttribute(name);
        else if (element.getAttribute(name) !== located.join(", "))
          element.setAttribute(name, located.join(", "));
      }
    }
  }
}
