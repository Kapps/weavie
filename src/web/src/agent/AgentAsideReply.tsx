import { createMemo, type JSX, Show } from "solid-js";
import type { ClientSession } from "../bridge";
import { keyHint } from "../commands/key-hint";
import { CommandIds } from "../commands/types";
import { AgentCardReplyBox } from "./AgentCardReplyBox";
import { asideReplyBlocked, asideResult } from "./AgentPaneSideConversations";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { agentDisplay } from "./agent-display";
import { replyComposer } from "./composer-store";
import { PlayResults } from "./PlayResults";
import { playNestedReply } from "./word-player";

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
  // A side conversation at rest plays its latest reply from here, the end of the card, where its reader is.
  const result = createMemo(() => asideResult(props.entry));
  const play = (): JSX.Element => (
    <Show when={result()}>
      {(result) => (
        <PlayResults
          owedId={null}
          host={(button) => button.closest(".agent-aside-reply-row")}
          play={(row) => playNestedReply(row, result().id, agentDisplay().playbackWordsPerMinute)}
        />
      )}
    </Show>
  );
  return (
    <Show
      when={asideReplyBlocked(props.entry) === null}
      fallback={
        <>
          <Show when={result()}>
            <div class="agent-aside-reply-row">{play()}</div>
          </Show>
          <Show when={unsentText()}>
            {(text) => (
              <div class="agent-aside-reply">
                <div role="status">
                  {composer().state().error ?? asideReplyBlocked(props.entry)}
                </div>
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
        </>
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
          beside={play()}
        />
      </Show>
    </Show>
  );
}
