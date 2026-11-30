import { type AgentAnchor, type ClientSession, invokeCommandInSession } from "../bridge";
import type { CommandIds } from "../commands/types";
import { captureCommandUsage } from "../commands/usage-store";
import { notify } from "../notify/notify";
import * as state from "./composer-state";

export type {
  AgentAttachmentStatus,
  AgentComposerAttachment,
  AgentComposerState,
  AgentInvocation,
  AgentSelection,
} from "./composer-state";
export { clearReplyComposer, clearReplyComposers, commentedSelection } from "./composer-state";

import type { AgentInvocation, AgentSelection } from "./composer-state";

const main = (session: ClientSession): state.ComposerOwner =>
  state.composerOwner(session, state.MAIN_COMPOSER);
export const composerState = (session: ClientSession | null) =>
  state.composerState(session === null ? null : main(session));
export const setComposerDraft = (session: ClientSession, draft: string): void =>
  state.setComposerDraft(main(session), draft);
export const setComposerError = (session: ClientSession, error: string): void =>
  state.setComposerError(main(session), error);
export const captureAgentImagePaste = (event: ClipboardEvent, session: ClientSession): boolean =>
  state.captureAgentImagePaste(event, main(session));
export const removeComposerAttachment = (session: ClientSession, id: string): void =>
  state.removeComposerAttachment(main(session), id);
export const uploadAgentImage = (session: ClientSession, blob: Blob): void =>
  state.uploadAgentImage(main(session), blob);
export const attachAgentSelection = (session: ClientSession, selection: AgentSelection): void =>
  state.attachSelection(main(session), selection);
export const sendAgentSelection = (
  session: ClientSession,
  selection: AgentSelection,
  comment: string,
  place: Omit<AgentAnchor, "card"> | null,
): { id: string; anchor: AgentAnchor | null } | null => {
  const owner = main(session);
  const submission = state.prepareSelection(owner, selection, comment);
  if (submission === null) return null;
  const anchor = place === null ? null : { ...place, card: submission.id };
  state.publishAgent(owner, "submit", { ...submission, anchor });
  return { id: submission.id, anchor };
};

type PreparedSubmission = NonNullable<ReturnType<typeof state.prepareSubmission>>;

// A reply box's composer: its own draft and attachments under `key`, sent by `deliver`. It is its owner's for
// good: a transcript reload replaces every reply composer, and a captured one then does nothing.
function boxComposer(
  session: ClientSession,
  key: string,
  needsText: boolean,
  opening: (owner: state.ComposerOwner) => void,
  deliver: (owner: state.ComposerOwner, submission: PreparedSubmission) => void,
) {
  const owner = state.composerOwner(session, key);
  return {
    /** Whether an attachment alone is not enough to send. */
    needsText,
    state: () => state.composerState(owner),
    setDraft: (draft: string) => state.setComposerDraft(owner, draft),
    setError: (error: string) => state.setComposerError(owner, error),
    uploadImage: (blob: Blob) => state.uploadAgentImage(owner, blob),
    attachSelection: (selection: AgentSelection) => state.attachSelection(owner, selection),
    sendSelection: (selection: AgentSelection, comment: string) => {
      const submission = state.prepareSelection(owner, selection, comment);
      if (submission !== null) deliver(owner, submission);
    },
    captureImagePaste: (event: ClipboardEvent) => state.captureAgentImagePaste(event, owner),
    removeAttachment: (id: string) => state.removeComposerAttachment(owner, id),
    setOpen: (open: boolean) => {
      state.setReplyOpen(owner, open);
      if (open) opening(owner);
    },
    submit: (): boolean => {
      const submission = state.prepareSubmission(
        owner,
        state.composerState(owner).draft.trim(),
        null,
      );
      if (submission === null) return false;
      deliver(owner, submission);
      return true;
    },
  };
}

export type ReplyComposer = ReturnType<typeof boxComposer>;

/** The composer of a BTW's reply box. */
export const replyComposer = (session: ClientSession, conversationId: string): ReplyComposer =>
  boxComposer(
    session,
    conversationId,
    false,
    () => {},
    (owner, submission) => state.publishAgent(owner, "replyAside", { conversationId, submission }),
  );

/** Where a transcript selection is attached or sent as a standalone comment. */
export function conversationSelections(
  session: ClientSession,
  aside: { id: string; unavailable: () => string | null } | undefined,
) {
  if (aside !== undefined) {
    const composer = replyComposer(session, aside.id);
    const available = (): boolean => {
      const reason = aside.unavailable();
      if (reason !== null) notify("warn", reason);
      return reason === null;
    };
    return {
      session,
      unavailable: aside.unavailable,
      attachSelection: (selection: AgentSelection) => {
        if (available()) composer.attachSelection(selection);
      },
      sendSelection: (selection: AgentSelection, comment: string) => {
        if (available()) composer.sendSelection(selection, comment);
      },
    };
  }
  return {
    session,
    unavailable: () => null,
    attachSelection: (selection: AgentSelection) => attachAgentSelection(session, selection),
    sendSelection: (selection: AgentSelection, comment: string) =>
      sendAgentSelection(session, selection, comment, null),
  };
}

export type ConversationSelections = ReturnType<typeof conversationSelections>;

/**
 * The composer of a follow-up box keyed `key`: each prompt goes to the main conversation carrying `anchor`, its
 * card's, and the box opens holding what `selection` is now, so the follow-up is about the same code. `sent`
 * receives each submission's id. A follow-up needs text.
 */
export const followUpComposer = (
  session: ClientSession,
  key: string,
  anchor: AgentAnchor,
  selection: () => AgentSelection | null,
  sent: (submissionId: string) => void,
): ReplyComposer =>
  boxComposer(
    session,
    key,
    // A follow-up's row in the transcript is its text, which is how its card finds it.
    true,
    (owner) => {
      // Whatever excerpt an earlier opening left is of the code as it was then.
      for (const attachment of state.composerState(owner).attachments)
        if (attachment.kind === "selection") state.removeComposerAttachment(owner, attachment.id);
      const excerpt = selection();
      if (excerpt !== null) state.attachSelection(owner, excerpt);
    },
    (owner, submission) => {
      state.publishAgent(owner, "submit", { ...submission, anchor });
      sent(submission.id);
    },
  );

export function submitAgentTurn(
  session: ClientSession,
  invocation: AgentInvocation | null,
): boolean {
  const submission = state.prepareSubmission(
    main(session),
    composerState(session).draft.trim(),
    invocation,
  );
  if (submission === null) return false;
  state.publishAgent(main(session), "submit", submission);
  return true;
}

export function submitAgentAside(
  session: ClientSession,
  commandId: typeof CommandIds.askAgentAside | typeof CommandIds.askAgentFreshAside,
  prompt: string,
  invocation: AgentInvocation | null,
  query: string,
): boolean {
  const submission = state.prepareSubmission(main(session), prompt, invocation);
  if (submission === null) return false;
  const record = captureCommandUsage(session.connection.id, commandId, query);
  void invokeCommandInSession(session, commandId, {
    question: submission.prompt,
    submissionId: submission.id,
    kind: submission.kind,
    commandName: submission.commandName,
    attachmentIds: submission.attachmentIds,
    selections: submission.selections,
  }).then((result) => {
    if (result.ok && !result.cancelled) record();
    state.settleSubmission(main(session), {
      id: submission.id,
      attachmentIds: result.ok
        ? [...submission.attachmentIds, ...submission.selections.map((selection) => selection.id)]
        : [],
      status: result.ok ? "accepted" : "rejected",
      error: result.error ?? "",
    });
  });
  return true;
}
