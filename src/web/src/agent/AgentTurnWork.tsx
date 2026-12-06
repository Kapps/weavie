import { type JSX, Show } from "solid-js";
import { liveKeyHint } from "../commands/keys-live";
import { runCommandWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { DISCLOSURE_ROW, DisclosureIcon } from "./AgentDisclosure";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { WorkingCardLink, WorkingElapsed, workingLabel } from "./AgentWorkingStatus";

export function AgentTurnWork(props: { entry: AgentTranscriptEntry }): JSX.Element {
  const turn = () => props.entry.turnWork!;
  const busy = () => turn().working !== null || turn().pending !== null;
  const label = () => (busy() ? workingLabel(turn().pending) : props.entry.label);
  return (
    <article class="agent-entry agent-entry-updates" data-agent-turn-work={props.entry.id}>
      <div
        class="agent-turn-head"
        classList={{ "agent-working": busy(), waiting: turn().pending !== null }}
      >
        <button
          type="button"
          class={`${DISCLOSURE_ROW} agent-turn-toggle`}
          classList={{ "agent-updates-toggle": turn().folded && props.entry.detailCount > 0 }}
          aria-expanded={props.entry.updatesOpen}
          title={`Expand or Collapse Turn Activity${liveKeyHint(CommandIds.toggleTurnWork)}`}
          onClick={() =>
            void runCommandWithFeedback(CommandIds.toggleTurnWork, { rowId: props.entry.id })
          }
        >
          <DisclosureIcon />
          <span class="agent-turn-summary">
            <span class="agent-working-label" role={busy() ? "status" : undefined}>
              {label()}
            </span>
            <Show when={props.entry.summary}> · {props.entry.summary}</Show>
            <Show when={turn().agents > 0}>
              {" "}
              · {turn().agents} {turn().agents === 1 ? "subagent" : "subagents"}
            </Show>
          </span>
          <WorkingElapsed startedAt={turn().working?.startedAt ?? null} />
          <Show when={props.entry.text}>
            <span class="agent-thought-preview">{props.entry.text}</span>
          </Show>
        </button>
        <Show when={turn().working?.card}>{(card) => <WorkingCardLink card={card()} />}</Show>
      </div>
    </article>
  );
}
