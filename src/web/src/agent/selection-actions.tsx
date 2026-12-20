import { MessageSquare, Plus } from "lucide-solid";
import { createSignal, Show } from "solid-js";
import { render } from "solid-js/web";
import { registerViewFeature } from "../bridge";
import { modalActive, onModalOpened } from "../chrome/modal-state";
import { insideOmnibar } from "../chrome/omnibar-controller";
import { evaluateWhen, setContext } from "../commands/context";
import { liveKeyHintInCatalog } from "../commands/keys-live";
import { type CommandHandler, dispatchCommand, registerCommand } from "../commands/registry";
import { CommandIds } from "../commands/types";
import {
  type AgentSelection,
  type ConversationSelections,
  commentedSelection,
} from "./composer-store";
import "./selection-actions.css";

/** The screen position of a selection and the source that scrolls it. */
export interface SelectionPoint {
  x: number;
  y: number;
  source: Node;
  /** A popover to leave visible beside the comment, or above or below it in a narrow window. */
  beside?: DOMRect;
}

function commentPosition({ x, y, beside }: SelectionPoint): string {
  let above = y > window.innerHeight / 2;
  let edge = above ? y - 24 : y + 4;
  if (beside) {
    above = beside.top > window.innerHeight - beside.bottom;
    const fits = beside.right + 8 + 360 <= window.innerWidth - 8;
    x = fits ? beside.right + 8 : beside.left;
    edge = fits ? (above ? beside.bottom : beside.top) : above ? beside.top - 8 : beside.bottom + 8;
  }
  const inset = Math.max(8, above ? window.innerHeight - edge : edge);
  return `left:clamp(8px, ${x}px, calc(100vw - 368px));${above ? "bottom" : "top"}:${inset}px;max-height:calc(100vh - ${inset + 8}px)`;
}

let releaseCurrent: (() => void) | null = null;

/** Where Send takes a selection and its comment. */
export type SelectionSend = (selection: AgentSelection, comment: string) => void;

type SelectionTarget =
  | { kind: "selection" }
  | { kind: "comment"; name: string }
  | { kind: "line"; line: number; start: "toolbar" | "question" };

/** The selection toolbar of one surface. */
export type SelectionActions = ReturnType<typeof createSelectionActions>;

/**
 * A captured excerpt belongs to its source and exact session, even while a command takes focus. `blocked` says why
 * Send can't go where the surface sends, or null when it can; `held` hears the toolbar or comment box open and close.
 */
export function createSelectionActions(
  { session, attachSelection, unavailable }: ConversationSelections,
  blocked: () => string | null,
  held: (open: boolean) => void,
) {
  let release: (() => void) | null = null;
  let commentOpen = (): boolean => false;
  let draft: HTMLTextAreaElement | null = null;
  const clear = (): void => release?.();
  /** The selection moved on screen: a toolbar would sit off it, while a comment being written stays. */
  const moved = (): void => {
    if (!commentOpen()) clear();
  };
  const open = (
    selection: () => AgentSelection,
    point: SelectionPoint,
    deliver: SelectionSend,
    target: SelectionTarget,
  ): boolean => {
    const direct =
      target.kind === "comment" || (target.kind === "line" && target.start === "question");
    // Asked again for the comment being written: its draft stays.
    if (direct && draft !== null) {
      draft.focus();
      return true;
    }
    if (session.closed || modalActive() || unavailable() !== null) return false;
    releaseCurrent?.();
    // A queued scroll can arrive after the toolbar opens. Only an offset changed since opening moved it.
    const scrollOffsets = new Map<Element, { left: number; top: number }>();
    for (
      let node: Node | null = !direct ? point.source : null;
      node !== null;
      node = node.parentNode
    ) {
      if (node instanceof Element)
        scrollOffsets.set(node, { left: node.scrollLeft, top: node.scrollTop });
    }
    const line = target.kind === "line" ? target.line : null;
    const label = line === null ? "Comment on Selection" : `Ask agent about line ${line}`;
    const askCommands =
      line === null
        ? [CommandIds.commentAgentSelection]
        : [CommandIds.askAgentAboutLine, CommandIds.commentAgentSelection];
    const attachLabel =
      line === null ? "Attach Selection to Prompt" : `Attach line ${line} to prompt`;
    const fieldLabel = line === null ? "Comment" : "Question for the agent";
    const previousFocus = document.activeElement;
    const root = document.createElement("div");
    document.body.append(root);
    const [commenting, setCommenting] = createSignal(direct);
    commentOpen = commenting;
    const [comment, setComment] = createSignal("");
    const note = (): string => comment().trim();
    const attach = (): boolean => {
      if (unavailable() !== null) return true;
      attachSelection(note() === "" ? selection() : commentedSelection(selection(), note()));
      clear();
      return true;
    };
    const sendBlocked = (): string | null => unavailable() ?? blocked();
    const send = (): boolean => {
      if (sendBlocked() !== null) return true;
      deliver(selection(), note());
      clear();
      return true;
    };
    // An empty note still consumes the key, so Enter neither types a newline nor reaches another binding.
    const commented = (act: () => boolean) => (): boolean =>
      commenting() && (note() === "" || act());
    const owned =
      (run: () => boolean): CommandHandler =>
      (_args, context) =>
        context.session === session && run();
    const offCommands = [
      registerCommand(CommandIds.attachAgentSelection, owned(attach)),
      registerCommand(
        CommandIds.commentAgentSelection,
        owned(() => unavailable() !== null || setCommenting(true)),
      ),
      registerCommand(CommandIds.sendAgentSelectionComment, owned(commented(send))),
      registerCommand(CommandIds.addAgentSelectionComment, owned(commented(attach))),
    ];
    setContext("agentSelectionAttachable", true);
    const title = (label: string, ...commands: string[]): string =>
      label + liveKeyHintInCatalog(session.connection.id, ...commands);
    const unmount = render(
      () => (
        <Show
          when={commenting()}
          fallback={
            <div
              class="selection-actions"
              role="toolbar"
              aria-label="Selection actions"
              style={`left:${Math.max(8, Math.min(point.x, window.innerWidth - 88))}px;top:${Math.max(8, Math.min(point.y + 4, window.innerHeight - 44))}px`}
              onPointerDown={(event) => event.preventDefault()}
            >
              <button
                type="button"
                class="ui-icon-button"
                aria-label={label}
                disabled={unavailable() !== null}
                title={unavailable() ?? title(label, ...askCommands)}
                onClick={() => void dispatchCommand(CommandIds.commentAgentSelection)}
              >
                <MessageSquare aria-hidden="true" />
              </button>
              <button
                type="button"
                class="ui-icon-button"
                aria-label={attachLabel}
                disabled={unavailable() !== null}
                title={unavailable() ?? title(attachLabel, CommandIds.attachAgentSelection)}
                onClick={() => void dispatchCommand(CommandIds.attachAgentSelection)}
              >
                <Plus aria-hidden="true" />
              </button>
            </div>
          }
        >
          <section
            class="selection-comment"
            data-comment-box
            role="dialog"
            aria-label={target.kind === "comment" ? target.name : label}
            style={commentPosition(point)}
          >
            <Show when={line !== null}>
              <div class="ui-section-label">{label}</div>
            </Show>
            <label class="ui-draft ui-field ui-draft-resize">
              <textarea
                data-agent-selection-comment
                aria-label={fieldLabel}
                placeholder={fieldLabel}
                rows={3}
                ref={(element) => {
                  draft = element;
                  queueMicrotask(() => element.focus());
                }}
                value={comment()}
                onInput={(event) => setComment(event.currentTarget.value)}
              />
            </label>
            <Show when={unavailable()}>
              {(reason) => <div role="status">{reason()}. Your comment is available to copy.</div>}
            </Show>
            <div class="selection-comment-actions">
              <button type="button" class="ui-button" title="Cancel (Esc)" onClick={clear}>
                Cancel
              </button>
              <button
                type="button"
                class="ui-button"
                disabled={note() === "" || unavailable() !== null}
                title={
                  unavailable() ?? title("Add to context", CommandIds.addAgentSelectionComment)
                }
                onClick={attach}
              >
                Add to context
              </button>
              <button
                type="button"
                class="ui-button ui-button-primary"
                disabled={note() === "" || sendBlocked() !== null}
                title={
                  sendBlocked() ??
                  (evaluateWhen("compact")
                    ? "Send"
                    : title("Send", CommandIds.sendAgentSelectionComment))
                }
                onClick={send}
              >
                Send
              </button>
            </div>
          </section>
        </Show>
      ),
      root,
    );
    const trigger = direct && point.source instanceof HTMLButtonElement ? point.source : null;
    const onPress = (event: Event): void => {
      if (trigger?.contains(event.target as Node)) return;
      if (root.contains(event.target as Node) || insideOmnibar(event.target as Node)) return;
      clear();
    };
    const onScroll = (event: Event): void => {
      if (commentOpen()) return;
      const node = event.target === document ? document.scrollingElement : event.target;
      if (!(node instanceof Element)) return;
      const offset = scrollOffsets.get(node);
      if (offset && (node.scrollLeft !== offset.left || node.scrollTop !== offset.top)) clear();
    };
    const onKey = (event: KeyboardEvent): void => {
      if (event.key === "Escape") {
        event.preventDefault();
        event.stopPropagation();
        clear();
      }
    };
    release = () => {
      if (releaseCurrent === release) releaseCurrent = null;
      release = null;
      draft = null;
      trigger?.setAttribute("aria-expanded", "false");
      held(false);
      commentOpen = () => false;
      for (const off of offCommands) off();
      setContext("agentSelectionAttachable", false);
      document.removeEventListener("pointerdown", onPress, true);
      document.removeEventListener("scroll", onScroll, true);
      document.removeEventListener("keydown", onKey);
      const restoreFocus = root.contains(document.activeElement);
      unmount();
      root.remove();
      if (restoreFocus && previousFocus instanceof HTMLElement && previousFocus.isConnected)
        previousFocus.focus({ preventScroll: true });
    };
    releaseCurrent = release;
    trigger?.setAttribute("aria-expanded", "true");
    document.addEventListener("pointerdown", onPress, true);
    document.addEventListener("scroll", onScroll, true);
    document.addEventListener("keydown", onKey);
    held(true);
    return true;
  };
  const offModal = onModalOpened(clear);
  const offSession = registerViewFeature((shown) => (shown === session ? clear : undefined));
  session.signal.addEventListener("abort", clear);
  return {
    /** The toolbar for a completed selection. */
    show: (selection: AgentSelection, point: SelectionPoint, deliver: SelectionSend) =>
      open(() => selection, point, deliver, { kind: "selection" }),
    line: (
      line: number,
      start: "toolbar" | "question",
      selection: AgentSelection,
      point: SelectionPoint,
      deliver: SelectionSend,
    ) => open(() => selection, point, deliver, { kind: "line", line, start }),
    /** A whole item can move while the draft is open. Resolve its context on Send or Add to context. */
    comment: (
      name: string,
      selection: () => AgentSelection,
      point: SelectionPoint,
      deliver: SelectionSend,
    ) => open(selection, point, deliver, { kind: "comment", name }),
    clear,
    moved,
    dispose: () => {
      clear();
      offSession();
      offModal();
      session.signal.removeEventListener("abort", clear);
    },
  };
}
