import { createEffect, createSignal, type JSX, on, onCleanup, Show } from "solid-js";
import type { AgentBlock, ClientSession } from "../bridge";
import { liveKeyHint } from "../commands/keys-live";
import { runCommandInSessionWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { AgentFindingBody, findingSelections, missingFindingEvidence } from "./AgentFindingBody";
import type { FindingEvent, FindingReaders } from "./finding-readers";

export function FindingEvidence(props: {
  event: FindingEvent;
  readers: FindingReaders;
  session: ClientSession;
  surface: "peek" | "activity";
}): JSX.Element {
  const [block, setBlock] = createSignal<AgentBlock | null>();
  const [error, setError] = createSignal("");
  const selections = findingSelections(props.session, props.event.conversationId);
  createEffect(
    on(
      () => props.event,
      (event) => {
        let active = true;
        onCleanup(() => {
          active = false;
        });
        setError("");
        setBlock(undefined);
        // Once opened, this reader owns the body it loaded even if the canonical block changes underneath it.
        let loaded = false;
        const show = (value: AgentBlock | null) => {
          if (value && props.surface === "activity")
            props.readers.rememberActivityBody(event.key, value);
          setBlock(value);
        };
        createEffect(() => {
          if (loaded) return;
          const body = props.readers.savedBody(event);
          if (body !== undefined) {
            loaded = true;
            show(body);
            return;
          }
          if (!event.evidenceKey) return;
          loaded = true;
          void props.readers.revision(event).then(
            (value) => {
              if (active) show(value);
            },
            (failure: Error) => {
              if (active) setError(failure.message);
            },
          );
        });
      },
    ),
  );
  return (
    <>
      <Show when={props.event.change}>
        <p class="agent-finding-change">{props.event.change}</p>
      </Show>
      <Show when={block()} keyed>
        {(value) => (
          <AgentFindingBody
            block={value}
            surface={props.surface}
            pin={`${props.surface}:${props.event.key}`}
            selections={selections}
            session={props.session}
          />
        )}
      </Show>
      <Show when={error() || block() === null}>
        <p role="status">{error() || missingFindingEvidence}</p>
      </Show>
      <button
        type="button"
        class="ui-button"
        title={`View in conversation${liveKeyHint(CommandIds.showAgentFinding)}`}
        onClick={() => {
          props.readers.closePeek();
          void runCommandInSessionWithFeedback(props.session, CommandIds.showAgentFinding, {
            id: props.event.id,
            conversationId: props.event.conversationId,
          });
        }}
      >
        View in conversation
      </button>
    </>
  );
}
