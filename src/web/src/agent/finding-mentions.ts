// A finding's id written in emphasis or as code refers to that finding: it reads as a link that says what the
// finding found and shows its card in the pane. See docs/specs/findings.md.

import { createContext, untrack } from "solid-js";
import type { ClientSession } from "../bridge";
import { hasTextSelection } from "../commands/context";
import { runCommandInSessionWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { agentBlock } from "./block-store";
import { agentPaneModel } from "./pane-store";

/** Whether the prose here is the primary conversation's, whose findings its mentions name. */
export const FindingMentions = createContext(false);

// The id a mention's rendered text names: the renderer's typography turns hyphen runs into dashes.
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
    link.textContent = text.data;
    text.replaceWith(link);
  }
}

/** Says what a mention's finding found when it is hovered or focused, and shows the finding when it is pressed. */
export function installFindingMentions(host: HTMLElement, session: ClientSession): () => void {
  const mention = (event: Event): HTMLElement | null =>
    (event.target as Element).closest<HTMLElement>("[data-finding]");
  const describe = (event: Event): void => {
    const link = mention(event);
    if (link === null) return;
    const entry = untrack(() => agentPaneModel(session)?.findings().get(link.dataset.finding!));
    const block = entry?.block;
    link.title =
      block === undefined ? "" : (untrack(() => agentBlock(session, block.key))?.block.title ?? "");
  };
  const show = (event: MouseEvent): void => {
    const link = mention(event);
    // A drag that selected text in the mention is not a press; a key press has no pointer detail.
    if (link === null || (event.detail > 0 && hasTextSelection())) return;
    void runCommandInSessionWithFeedback(session, CommandIds.showAgentFinding, {
      id: link.dataset.finding,
    });
  };
  host.addEventListener("pointerover", describe);
  host.addEventListener("focusin", describe);
  host.addEventListener("click", show);
  return () => {
    host.removeEventListener("pointerover", describe);
    host.removeEventListener("focusin", describe);
    host.removeEventListener("click", show);
  };
}
