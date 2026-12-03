import { type JSX, Show } from "solid-js";
import { liveKeyHint, liveKeyLabel } from "../commands/keys-live";
import { dispatchCommand } from "../commands/registry";
import { CommandIds } from "../commands/types";
import type { AgentWorking } from "./AgentPaneModel";
import { liveNow } from "./live-clock";
import { formatElapsed, type PendingRequestKind } from "./turn-progress";

/** Live turn state shared by the desktop composer and compact pane header. */
export function AgentWorkingStatus(props: {
  compact: boolean;
  /** Whether Interrupt's key works from where this shows. */
  interruptHint: boolean;
  working: AgentWorking | null;
}): JSX.Element {
  const startedAt = (): number | null => props.working?.startedAt ?? null;
  const now = liveNow(() => startedAt() !== null);
  const elapsed = (): string => {
    const started = startedAt();
    return started === null ? "" : formatElapsed(now() - started);
  };
  const label = (): string => workingLabel(props.working?.pending ?? null);
  const interruptKey = (): string => liveKeyLabel(CommandIds.agentInterrupt);

  return (
    <Show when={props.working !== null}>
      <div
        class="agent-working"
        classList={{
          waiting: (props.working?.pending ?? null) !== null,
          "agent-working-compact": props.compact,
        }}
        title={
          props.compact ? [label(), props.working?.card].filter(Boolean).join(" · ") : undefined
        }
      >
        <span class="agent-working-spinner" aria-hidden="true" />
        <span class="agent-working-label" role="status">
          {label()}
        </span>
        <Show when={props.working?.card}>
          {(card) => (
            <>
              <span class="agent-working-dot" aria-hidden="true" />
              <button
                type="button"
                class="ui-link-button agent-working-card"
                title={`Jump to Working Card${liveKeyHint(CommandIds.agentJumpToWorking)}`}
                onClick={() => void dispatchCommand(CommandIds.agentJumpToWorking)}
              >
                {card()}
              </button>
            </>
          )}
        </Show>
        <Show when={startedAt() !== null}>
          <span class="agent-working-time">{elapsed()}</span>
        </Show>
        <Show when={props.interruptHint && interruptKey() !== ""}>
          <span class="agent-working-hint">{interruptKey()} to interrupt</span>
        </Show>
      </div>
    </Show>
  );
}

function workingLabel(pending: PendingRequestKind | null): string {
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
