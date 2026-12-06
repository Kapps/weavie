import { type JSX, onCleanup, onMount, Show } from "solid-js";
import type { ClientSession } from "../bridge";
import { AgentAttachmentStrip } from "./AgentAttachmentStrip";
import { registerComposerPasteTarget } from "./composer-clipboard";
import type { ReplyComposer } from "./composer-store";
import { agentImageBlob } from "./pasted-images";

export function AgentCardReply(props: {
  session: ClientSession;
  composer: ReplyComposer;
  label: string;
  /** The input's tooltip: pasting, with the shortcut where it reaches this box. */
  hint: string;
  /** Whether the box takes focus as it opens: only in the view where Reply was pressed. */
  autofocus: boolean;
  onClose: () => void;
}): JSX.Element {
  // Read where it is used: its host hands over a new one when the transcript reloads.
  const composer = () => props.composer;
  let textarea!: HTMLTextAreaElement;
  const canSubmit = () => {
    const state = composer().state();
    return (
      state.pendingSubmission === null &&
      state.attachments.every((attachment) => attachment.status === "ready") &&
      (state.draft.trim().length > 0 || (!composer().needsText && state.attachments.length > 0))
    );
  };
  onMount(() => {
    onCleanup(
      registerComposerPasteTarget(textarea, () => ({
        session: props.session,
        draft: () => composer().state().draft,
        setDraft: (draft) => composer().setDraft(draft),
        pasteImage: (mime, dataB64) => composer().uploadImage(agentImageBlob(mime, dataB64)),
      })),
    );
    if (props.autofocus) {
      queueMicrotask(() => {
        if (textarea.isConnected) textarea.focus();
      });
    }
  });
  const submit = (): void => {
    if (canSubmit()) composer().submit();
  };

  return (
    <div class="agent-aside-reply">
      <Show when={composer().state().attachments.length > 0}>
        <AgentAttachmentStrip
          session={props.session}
          attachments={composer().state().attachments}
          onRemove={(id) => composer().removeAttachment(id)}
        />
      </Show>
      <label class="ui-draft ui-field ui-field-content ui-draft-resize">
        <textarea
          ref={textarea}
          data-agent-paste-target
          aria-label={props.label}
          title={props.hint}
          rows={2}
          value={composer().state().draft}
          onInput={(event) => composer().setDraft(event.currentTarget.value)}
          onPaste={(event) => composer().captureImagePaste(event)}
          // On the element itself: a card between editor lines keeps key events from reaching the document.
          on:keydown={(event) => {
            if (event.key === "Escape") {
              event.preventDefault();
              props.onClose();
            } else if (event.key === "Enter" && !event.shiftKey && !event.isComposing) {
              event.preventDefault();
              submit();
            }
          }}
        />
      </label>
      <Show when={composer().state().error !== null}>
        <div class="agent-compose-error">{composer().state().error}</div>
      </Show>
      <div class="agent-aside-reply-actions">
        <button type="button" class="ui-button" onClick={props.onClose}>
          Cancel
        </button>
        <button type="button" class="ui-button" disabled={!canSubmit()} onClick={submit}>
          {composer().state().pendingSubmission !== null ? "Sending…" : "Reply"}
        </button>
      </div>
    </div>
  );
}
