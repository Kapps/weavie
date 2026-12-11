import { type JSX, Show } from "solid-js";
import { asideRefusal } from "../../agent/agent-controls-store";
import { agentPaneModel } from "../../agent/pane-store";
import type { ClientSession } from "../../bridge";
import { liveKeyHint } from "../../commands/keys-live";
import { runCommandInSessionWithFeedback } from "../../commands/registry";
import { CommandIds } from "../../commands/types";

import type { ChapterConcept } from "./review-chapters";

export function ConceptWalkthroughButton(props: {
  session: ClientSession;
  chapter: number;
  concept: ChapterConcept;
}): JSX.Element {
  const refusal = () => asideRefusal(props.session, CommandIds.askAgentFreshAside);
  const requests = () => agentPaneModel(props.session)!.conceptWalkthroughs;
  const state = () => requests().state(props.concept.id);
  const busy = () => state() != null && !state()?.failure && !state()?.blockId;
  const label = () =>
    state()?.blockId ? "Open walkthrough" : busy() ? "Generating…" : "Walk Through";

  const title = () => {
    if (state()?.blockId) return `Open walkthrough${liveKeyHint(CommandIds.openAgentCard)}`;
    if (busy()) return label();
    if (state()?.conversationId) return `Try again${liveKeyHint(CommandIds.retryWalkthrough)}`;
    return refusal() || `Walk Through Concept${liveKeyHint(CommandIds.reviewWalkThroughConcept)}`;
  };

  const activate = () => {
    const request = state();
    if (request?.blockId) {
      return runCommandInSessionWithFeedback(props.session, CommandIds.openAgentCard, {
        kind: "walkthrough",
        conversationId: request.conversationId,
        blockId: request.blockId,
      });
    }
    return requests().submit(props.concept.id, () =>
      request?.conversationId
        ? runCommandInSessionWithFeedback(props.session, CommandIds.retryWalkthrough, {
            conversationId: request.conversationId,
          })
        : runCommandInSessionWithFeedback(props.session, CommandIds.reviewWalkThroughConcept, {
            chapter: props.chapter,
            concept: props.concept.name,
            conceptId: props.concept.id,
          }),
    );
  };
  return (
    <>
      <button
        type="button"
        class="ui-button review-concept-walkthrough"
        classList={{ ready: !!state()?.blockId }}
        disabled={busy() || (!state()?.blockId && !!refusal())}
        aria-busy={busy()}
        title={title()}
        onClick={() => void activate()}
      >
        <Show when={busy()}>
          <span class="ui-icon" aria-hidden="true">
            <span class="ui-spinner" />
          </span>
        </Show>
        {label()}
      </button>
      <Show when={state()?.failure}>
        {(reason) => (
          <span class="review-concept-failure" role="status">
            {reason()}
          </span>
        )}
      </Show>
    </>
  );
}
