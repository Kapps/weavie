import { untrack } from "solid-js";
import { type ClientSession, mediaResourceUrl } from "../../bridge";
import { fileIndexFor } from "../../files/session-file-index";
import { embeddedMediaRevisions } from "../media/media-revision";
import { isWorkspaceAddress, srcsetCandidates, workspaceImagePath } from "./image-address";

const ADDRESSED = "img, video, source";
const one = (value: string): string[][] => (value.trim() === "" ? [] : [[value.trim()]]);
const CANDIDATES = { src: one, poster: one, srcset: srcsetCandidates };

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
        return candidates.some(([address = ""]) => isWorkspaceAddress(address))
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
    const revisionOf = embeddedMediaRevisions(session);
    const url = (address: string): string | null => {
      if (!isWorkspaceAddress(address)) return address;
      const path = workspaceImagePath(address, documentPath, workspace);
      return path === null ? null : mediaResourceUrl(session, path, revisionOf(path));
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
