// A finding's id written in emphasis or as code refers to that finding: it reads as a link that says what the
// finding found and opens its Quick peek. See docs/specs/findings.md.

import { createContext, untrack } from "solid-js";
import type { ClientSession } from "../bridge";
import { hasTextSelection } from "../commands/context";
import { liveKeyHint } from "../commands/keys-live";
import { CommandIds } from "../commands/types";
import { agentBlock } from "./block-store";
import type { PeekAnchor } from "./finding-readers";
import { agentPaneModel } from "./pane-store";

/** Whether the prose here is the primary conversation's, whose findings its mentions name. */
export const FindingMentions = createContext(false);

// The id a mention's rendered text names: the renderer's typography turns hyphen runs into dashes.
const owners = new WeakMap<HTMLElement, ClientSession>();
const idOf = (text: string): string => text.replaceAll("—", "---").replaceAll("–", "--");

/** Makes each mention of one of `findings` under `root` a control, and plain text again once its finding is gone. */
export function linkFindingMentions(
  root: HTMLElement,
  findings: ReadonlyMap<string, unknown>,
): void {
  for (const link of root.querySelectorAll<HTMLElement>("[data-finding]")) {
    if (!findings.has(link.dataset.finding!)) link.replaceWith(link.textContent ?? "");
  }
  for (const mention of root.querySelectorAll("em, code")) {
    const text = mention.firstChild;
    // Only plain text: an authored link inside the emphasis keeps its destination.
    if (mention.childNodes.length !== 1 || !(text instanceof Text)) continue;
    const id = idOf(text.data);
    if (!findings.has(id) || mention.closest("a, pre") !== null) continue;
    const link = document.createElement("button");
    link.type = "button";
    link.className = "agent-finding-ref";
    link.dataset.finding = id;
    link.setAttribute("aria-haspopup", "dialog");
    link.textContent = text.data;
    text.replaceWith(link);
  }
}

/** Says what a mention's finding found when it is hovered or focused, and shows the finding when it is pressed. */
export function installFindingMentions(host: HTMLElement, session: ClientSession): () => void {
  owners.set(host, session);
  const mention = (event: Event): HTMLElement | null =>
    (event.target as Element).closest<HTMLElement>("[data-finding]");
  const describe = (event: Event): void => {
    const link = mention(event);
    if (link === null) return;
    const entry = untrack(() => agentPaneModel(session)?.findings().get(link.dataset.finding!));
    const block = entry?.block;
    link.title =
      block === undefined
        ? ""
        : (untrack(() => agentBlock(session, block.key))?.block.title ?? "") +
          liveKeyHint(CommandIds.peekAgentFinding);
  };
  const show = (event: MouseEvent): void => {
    const link = mention(event);
    // A drag that selected text in the mention is not a press; a key press has no pointer detail.
    if (link === null || (event.detail > 0 && hasTextSelection())) return;
    const { left, width } = link.getBoundingClientRect();
    const clicked = event.detail > 0 ? (event.clientX - left) / width : null;
    openFindingPeek(session, { citation: link, clicked });
  };
  host.addEventListener("pointerover", describe);
  host.addEventListener("focusin", describe);
  host.addEventListener("click", show);
  return () => {
    owners.delete(host);
    host.removeEventListener("pointerover", describe);
    host.removeEventListener("focusin", describe);
    host.removeEventListener("click", show);
  };
}

export function openFindingPeek(session: ClientSession, anchor: PeekAnchor): boolean {
  const { citation } = anchor;
  if (owners.get(citation.closest<HTMLElement>(".agent-markdown")!) !== session) return false;
  const model = agentPaneModel(session);
  const key = model?.findings().get(citation.dataset.finding ?? "")?.block?.key;
  const readers = model?.readers;
  const event = key && readers?.latest().get(key);
  if (!event || !readers) return false;
  readers.showPeek(event.key, anchor);
  return true;
}
