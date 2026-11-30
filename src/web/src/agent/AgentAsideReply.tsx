import { type JSX, Show } from "solid-js";
import type { ClientSession } from "../bridge";
import { keyHint } from "../commands/key-hint";
import { CommandIds } from "../commands/types";
import { AgentCardReplyBox } from "./AgentCardReplyBox";
import { asideReplyBlocked } from "./AgentPaneSideConversations";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { replyComposer } from "./composer-store";

/** The side conversation's reply surface shared by its transcript card and editor tab. */
export function AgentAsideReply(props: {
  session: ClientSession;
  entry: AgentTranscriptEntry;
}): JSX.Element {
  const composer = () => replyComposer(props.session, props.entry.conversationId!);
  const unsentText = (): string => {
    const { draft, attachments } = composer().state();
    return [draft, ...attachments.flatMap((item) => (item.kind === "selection" ? [item.text] : []))]
      .filter(Boolean)
      .join("\n\n");
  };
  return (
    <Show
      when={asideReplyBlocked(props.entry) === null}
      fallback={
        <Show when={unsentText()}>
          {(text) => (
            <div class="agent-aside-reply">
              <div role="status">{composer().state().error ?? asideReplyBlocked(props.entry)}</div>
              <label class="ui-draft ui-field ui-field-content">
                <textarea
                  aria-label={`Unsent ${props.entry.label} text`}
                  readOnly
                  rows={3}
                  value={text()}
                />
              </label>
            </div>
          )}
        </Show>
      }
    >
      {/* The idle card offers Reply. During a turn, attached context opens the same draft. */}
      <Show when={!props.entry.asideActive || composer().state().replyOpen}>
        <AgentCardReplyBox
          session={props.session}
          composer={composer()}
          label={`Reply to ${props.entry.label}`}
          replyTitle="Reply"
          hint={`Paste text or images${keyHint(CommandIds.agentPaste)}`}
        />
      </Show>
    </Show>
  );
}
