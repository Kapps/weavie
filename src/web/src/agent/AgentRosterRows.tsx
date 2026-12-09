import { CircleStop } from "lucide-solid";
import { type JSX, Show } from "solid-js";
import type { ClientSession } from "../bridge";
import { liveKeyHint } from "../commands/keys-live";
import { runCommandWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import type { ScriptListItem } from "../messaging/protocol-types";
import { cardOf } from "./AgentPaneBlocks";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { type AgentBackgroundItem, backgroundRunning } from "./agent-background-store";
import { openCard, openCardTitle, ownCardOnFocus } from "./agent-cards";
import { scriptLive } from "./agent-scripts-store";
import { backgroundElapsed } from "./background-format";
import { scheduleText } from "./script-format";

/** A row's state and its note (elapsed time, or a script's schedule), each in its own column of the roster. */
function RosterStatus(props: { state: string; note: string | null }): JSX.Element {
  return (
    <>
      <small class="agent-entry-status">{props.state}</small>
      <small class="agent-entry-status agent-roster-time">{props.note}</small>
    </>
  );
}

/** A row's Stop: greyed out with the reason while its work can't be stopped, and an empty slot once hidden. */
function RosterStop(props: {
  name: string;
  shown: boolean;
  stopId: string | null;
  blocked: string;
  command: string;
  title: string;
}): JSX.Element {
  return (
    <Show
      when={props.shown}
      fallback={<span class="ui-icon-button agent-roster-stop-none" aria-hidden="true" />}
    >
      <button
        type="button"
        class="ui-icon-button agent-roster-stop"
        aria-label={`Stop ${props.name}`}
        aria-disabled={props.stopId === null}
        title={
          props.stopId === null ? props.blocked : `${props.title}${liveKeyHint(props.command)}`
        }
        onClick={() =>
          props.stopId !== null && void runCommandWithFeedback(props.command, { id: props.stopId })
        }
      >
        <CircleStop aria-hidden="true" />
      </button>
    </Show>
  );
}

export const subagentRunning = (entry: AgentTranscriptEntry): boolean =>
  entry.subagent?.state === "running";

/** A subagent's row, which opens its transcript, above the requests it is waiting on. */
export function SubagentRow(props: {
  entry: AgentTranscriptEntry;
  now: number;
  session: ClientSession;
  pending: JSX.Element;
}): JSX.Element {
  const info = () => props.entry.subagent!;
  const own = ownCardOnFocus(() => ({
    session: props.session,
    card: cardOf(props.entry)!,
    toggle: null,
    play: null,
  }));
  return (
    <article
      data-agent-subagent={props.entry.conversationId}
      data-state={info().state}
      onFocusIn={own}
      onPointerDown={own}
    >
      <div class="agent-roster-row">
        <button
          type="button"
          class="ui-row agent-subagent-select"
          aria-label={info().name}
          title={openCardTitle()}
          onClick={() => void openCard(props.session, cardOf(props.entry)!)}
        >
          <span class="agent-subagent-name">
            {info().name}
            <Show when={info().via}>
              {(via) => <span class="agent-roster-via"> · via {via()}</span>}
            </Show>
          </span>
          <RosterStatus
            state={info().state}
            note={backgroundElapsed(
              info().state,
              info().startedAtMs,
              info().completedAtMs,
              props.now,
            )}
          />
        </button>
        <RosterStop
          name={info().name}
          shown={subagentRunning(props.entry)}
          stopId={null}
          blocked="A subagent can't be stopped on its own"
          command={CommandIds.stopBackgroundTask}
          title="Stop Background Task"
        />
      </div>
      <Show when={(props.entry.pendingEntries?.length ?? 0) > 0}>{props.pending}</Show>
    </article>
  );
}

/** A background task's row, which opens its tab. */
export function TaskRow(props: { item: AgentBackgroundItem; now: number }): JSX.Element {
  return (
    <div
      class="agent-roster-row"
      data-background-item={props.item.id}
      data-state={props.item.state}
    >
      <button
        type="button"
        class="ui-row agent-subagent-select"
        title="Open Background Work"
        onClick={() =>
          void runCommandWithFeedback(CommandIds.openBackgroundItem, { id: props.item.id })
        }
      >
        <span class="agent-subagent-name">{props.item.name}</span>
        <RosterStatus
          state={props.item.state}
          note={backgroundElapsed(
            props.item.state,
            props.item.startedAtMs,
            props.item.endedAtMs,
            props.now,
          )}
        />
      </button>
      <RosterStop
        name={props.item.name}
        shown={backgroundRunning(props.item)}
        stopId={props.item.canStop ? props.item.id : null}
        blocked="This task can't be stopped on its own"
        command={CommandIds.stopBackgroundTask}
        title="Stop Background Task"
      />
    </div>
  );
}

/** An armed script's row, which opens its tab; its Stop stays, greyed out, once the script has ended. */
export function ScriptRow(props: { script: ScriptListItem }): JSX.Element {
  return (
    <div class="agent-roster-row" data-script={props.script.id} data-state={props.script.state}>
      <button
        type="button"
        class="ui-row agent-subagent-select"
        title={`Open Script${liveKeyHint(CommandIds.openScript)}`}
        onClick={() => void runCommandWithFeedback(CommandIds.openScript, { id: props.script.id })}
      >
        <span class="agent-subagent-name">
          {props.script.name}
          <Show when={props.script.library !== props.script.name && props.script.library}>
            {(entry) => <span class="agent-roster-via"> · {entry()}</span>}
          </Show>
        </span>
        <RosterStatus state={props.script.state} note={scheduleText(props.script.everySeconds)} />
      </button>
      <RosterStop
        name={props.script.name}
        shown={true}
        stopId={scriptLive(props.script.state) ? props.script.id : null}
        blocked="This script has ended"
        command={CommandIds.stopScript}
        title="Stop Script"
      />
    </div>
  );
}
