import { type JSX, Show } from "solid-js";
import { liveKeyHint } from "../commands/keys-live";
import { dispatchCommand } from "../commands/registry";
import { CommandIds } from "../commands/types";
import type { AgentWorking } from "./AgentPaneModel";
import { liveNow } from "./live-clock";
import { formatElapsed, type PendingRequestKind } from "./turn-progress";

/** Main's live status inside an inline reply card. */
export function AgentWorkingStatus(props: { working: AgentWorking | null }): JSX.Element {
  return (
    <Show when={props.working}>
      {(working) => (
        <div class="agent-working" classList={{ waiting: working().pending !== null }}>
          <span class="ui-icon">
            <span class="agent-working-spinner" aria-hidden="true" />
          </span>
          <span class="agent-working-label" role="status">
            {workingLabel(working().pending)}
          </span>
          <WorkingElapsed startedAt={working().startedAt} />
        </div>
      )}
    </Show>
  );
}

export function WorkingElapsed(props: { startedAt: number | null }): JSX.Element {
  const now = liveNow(() => props.startedAt !== null);
  return (
    <Show when={props.startedAt !== null}>
      <span class="agent-working-time">{formatElapsed(now() - props.startedAt!)}</span>
    </Show>
  );
}

export function WorkingCardLink(props: { card: string }): JSX.Element {
  return (
    <button
      type="button"
      class="ui-link-button agent-working-card"
      title={`Jump to Working Card${liveKeyHint(CommandIds.agentJumpToWorking)}`}
      onClick={() => void dispatchCommand(CommandIds.agentJumpToWorking)}
    >
      {props.card}
    </button>
  );
}

export function workingLabel(pending: PendingRequestKind | null): string {
  if (pending === "approval") {
    return "Waiting on your approval";
  }
  if (pending === "plan-review") {
    return "Waiting on your plan review";
  }
  if (pending === "authentication") {
    return "Waiting for sign in";
  }
  return pending === "input" ? "Waiting on your answer" : "Working";
}
