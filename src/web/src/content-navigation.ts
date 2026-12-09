import type { ClientSession } from "./bridge";
import { isWebContentLink, parseFileHref, parseFileReference } from "./content-links";
import { resolveBeside } from "./editor/fs-path";
import { isSafeAgentLink } from "./editor/preview/markdown-renderer";
import { openLink } from "./editor/source/source-links";
import { revealFileIn } from "./files/reveal";
import { clickedLink } from "./navigation";
import { notify } from "./notify/notify";
import { refLinkPrefixFor } from "./terminal/ref-link-store";
import { openUrlExternal } from "./terminal/terminal-links";

/** Shares authored and linkified Markdown navigation, with file links relative to their source document. */
export function installContentNavigation(
  element: HTMLElement,
  session: () => ClientSession | null,
  documentPath: () => string | null,
): () => void {
  const activate = (event: MouseEvent): void => {
    const link = clickedLink(event);
    if (link === undefined) return;
    const { anchor, href } = link;
    event.preventDefault();
    try {
      const target = anchor.getAttribute("data-agent-target") ?? href;
      const kind = anchor.getAttribute("data-agent-kind");
      if (kind === "ref") {
        const owner = session();
        const prefix = owner === null ? null : refLinkPrefixFor(owner);
        if (prefix !== null) openUrlExternal(prefix + target.slice(1));
      } else if (kind !== "file" && isWebContentLink(target)) {
        openLink(session(), new URL(target, anchor.baseURI).href);
      } else if (target.startsWith("#")) {
        if (target.length > 1) {
          const fragment = CSS.escape(decodeURIComponent(target.slice(1)));
          element.querySelector(`#${fragment}, [data-md-heading="${fragment}"]`)?.scrollIntoView();
        }
      } else if (target.length > 0 && (kind === "file" || isSafeAgentLink(target))) {
        const file = kind === "file" ? parseFileReference(target) : parseFileHref(target);
        let { path } = file;
        const source = documentPath();
        if (source !== null && !/^(?:[A-Za-z]:|[\\/]|~)/.test(path)) {
          path = resolveBeside(source, path);
        }
        revealFileIn(session(), path, "anchor" in file ? file.anchor : file.line, true);
      }
    } catch (error: unknown) {
      notify("warn", `Could not open link: ${String(error)}`);
    }
  };
  element.addEventListener("click", activate);
  element.addEventListener("auxclick", activate);
  return () => {
    element.removeEventListener("click", activate);
    element.removeEventListener("auxclick", activate);
  };
}
