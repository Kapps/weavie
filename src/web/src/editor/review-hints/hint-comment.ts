import { type Accessor, createEffect, on, onCleanup } from "solid-js";
import {
  type AgentSelection,
  attachAgentSelection,
  commentedSelection,
} from "../../agent/composer-store";
import { createSelectionActions } from "../../agent/selection-actions";
import type { ClientSession } from "../../bridge";
import { sessionInfo } from "../../chrome/session-store";
import { notify } from "../../notify/notify";
import { editorSelectionSender } from "../editor-selection-actions";
import { monaco } from "../monaco-setup";
import type { PlacedHint } from "./hint-anchor";
import { hintText, type OpenHint, openedHint, openHint } from "./review-hints-store";

export const COMMENT_HINT = "Comment on Review Hint";

export function commentUnavailable(session: ClientSession): string | null {
  const surface = sessionInfo(session)?.agentSurface;
  return surface === "structured" || surface === "terminal"
    ? null
    : "The reviewing agent is unavailable";
}

function about({ hint, line, changed }: PlacedHint): AgentSelection {
  const location = `${hint.path}:${line}`;
  return {
    label: `${location.split(/[\\/]/).at(-1)} — ${hint.title}`,
    text: `Review hint #${hint.id} at ${location}\n${hintText(hint)}\n\nReviewed line${changed ? " (since edited)" : ""}:\n${hint.quote}`,
  };
}

/** The palette can ask to comment before Monaco has placed the popover. */
export function bindHintComment(
  request: Accessor<OpenHint["comment"]>,
  current: Accessor<PlacedHint>,
  popover: HTMLElement,
) {
  let button!: HTMLButtonElement;
  let comment: ReturnType<typeof hintComment> | undefined;
  let positioned = false;
  let pending: OpenHint["comment"];
  const openPending = () => {
    if (!positioned || !pending) return;
    comment ??= hintComment(pending, current, button, popover);
    pending = undefined;
    comment.open();
  };
  createEffect(
    on(request, (asked) => {
      pending = asked;
      openPending();
    }),
  );
  onCleanup(() => comment?.dispose());
  return {
    button: (element: HTMLButtonElement) => {
      button = element;
    },
    afterRender: (position: monaco.editor.ContentWidgetPositionPreference | null) => {
      positioned = position !== null;
      openPending();
    },
  };
}

function hintComment(
  { connection, showAgent }: NonNullable<OpenHint["comment"]>,
  current: Accessor<PlacedHint>,
  button: HTMLButtonElement,
  popover: HTMLElement,
) {
  const { session, model, editor } = connection;
  const id = current().hint.id;
  const liveLine = () => connection.reviewHints.lineOf(id)!;
  const unavailable = () => commentUnavailable(session);
  const terminal = () => sessionInfo(session)?.agentSurface === "terminal";
  const prompt = (text: string, submit: boolean) =>
    session.feature("terminal.agent").publish("prompt", { text, submit });
  const finish = (reveal: boolean) => {
    openHint(session, null);
    if (reveal) showAgent();
  };
  const attachSelection = (selection: AgentSelection) => {
    if (terminal()) prompt(selection.text, false);
    else attachAgentSelection(session, selection);
    finish(true);
  };
  const sendSelection = (selection: AgentSelection, comment: string) => {
    if (terminal()) {
      prompt(commentedSelection(selection, comment).text, true);
      finish(true);
      return;
    }
    const line = liveLine();
    const range = new monaco.Range(line, 1, line, model.getLineMaxColumn(line));
    const send = editorSelectionSender(connection, range, "item");
    finish(!send(selection, comment));
  };
  const actions = createSelectionActions(
    { session, unavailable, attachSelection, sendSelection },
    () => null,
    (held) => {
      const open = openedHint(session);
      if (!held && open?.owner === editor && open.id === id)
        openHint(session, { id: open.id, owner: editor, pinned: true });
    },
  );
  return {
    open: () => {
      const reason = unavailable();
      if (reason !== null) {
        notify("info", reason, "review-hints");
        openHint(session, null);
        return;
      }
      const beside = popover.getBoundingClientRect();
      actions.comment(
        { name: COMMENT_HINT, kind: "comment" },
        () => about({ ...current(), line: liveLine() }),
        { x: beside.right, y: beside.top, source: button, beside },
        sendSelection,
      );
    },
    dispose: actions.dispose,
  };
}
