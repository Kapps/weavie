import { For, type JSX, onCleanup, onMount, Show } from "solid-js";
import type { ClientSession } from "../bridge";
import { createHorizontalOverflow, scrollWheelHorizontally } from "../chrome/horizontal-overflow";
import { rovingTarget } from "../chrome/roving-focus";
import { liveKeyHintForArgs } from "../commands/keys-live";
import {
  registerCommand,
  runCommandInSessionWithFeedback,
  runCommandWithFeedback,
} from "../commands/registry";
import { CommandIds } from "../commands/types";
import { cardOf, requestedWalkthrough } from "./AgentPaneBlocks";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { cardName, openCard, openCardTitle } from "./agent-cards";

/** A roving-focus toolbar above the composer: every expanded dashboard and BTW, which ✕ collapses. */
export function AgentStrip(props: {
  session: ClientSession;
  cards: readonly AgentTranscriptEntry[];
}): JSX.Element {
  let strip: HTMLDivElement | undefined;
  const buttons = (): HTMLButtonElement[] => [...(strip?.querySelectorAll("button") ?? [])];
  const focusAt = (index: number): void => {
    const all = buttons();
    const target = all[index];
    for (const button of all) button.tabIndex = button === target ? 0 : -1;
    target?.focus({ preventScroll: true });
    // Unlike focus's own scroll, this honors the scroll padding that keeps the pill clear of the edge fades.
    target?.scrollIntoView({ block: "nearest", inline: "nearest" });
  };
  const { overflow, track } = createHorizontalOverflow();
  const onKeyDown = (event: KeyboardEvent): void => {
    const all = buttons();
    const next = rovingTarget(
      event.key,
      all.indexOf(document.activeElement as HTMLButtonElement),
      all.length,
    );
    if (next === null) return;
    event.preventDefault();
    focusAt(next);
  };
  onMount(() =>
    onCleanup(
      registerCommand(CommandIds.focusAgentStrip, (_args, context) => {
        if (context.session !== props.session || buttons().length === 0) return false;
        focusAt(0);
        return true;
      }),
    ),
  );

  return (
    <Show when={props.cards.length > 0}>
      <div
        ref={strip}
        class="agent-status-line agent-strip"
        role="toolbar"
        aria-label="Cards"
        onKeyDown={onKeyDown}
      >
        <div
          ref={track}
          class="agent-status-scroll"
          onWheel={scrollWheelHorizontally}
          classList={{ "overflow-left": overflow().left, "overflow-right": overflow().right }}
        >
          <For each={props.cards}>
            {(entry, index) => {
              const reader = () => requestedWalkthrough(entry);
              const showRequest = () => entry.walkthroughRequest && !reader();
              const requestHint = () =>
                liveKeyHintForArgs(
                  CommandIds.agentJumpToWorking,
                  (args) =>
                    ((args as { rowId?: unknown } | undefined)?.rowId ?? entry.id) === entry.id,
                );
              return (
                <span class="agent-strip-card" data-strip-card={entry.id}>
                  <button
                    type="button"
                    class="agent-status-segment"
                    data-walkthrough-request-row={showRequest() ? entry.id : undefined}
                    tabIndex={index() === 0 ? 0 : -1}
                    title={
                      showRequest() ? `Show walkthrough request${requestHint()}` : openCardTitle()
                    }
                    onClick={() =>
                      showRequest()
                        ? void runCommandInSessionWithFeedback(
                            props.session,
                            CommandIds.agentJumpToWorking,
                            { rowId: entry.id },
                          )
                        : void openCard(props.session, cardOf(reader() ?? entry)!)
                    }
                  >
                    <span class="agent-status-value agent-strip-name">
                      {cardName(reader() ?? entry)}
                    </span>
                  </button>
                  <button
                    type="button"
                    class="agent-status-segment agent-strip-collapse"
                    tabIndex={-1}
                    aria-label={`Collapse ${cardName(entry)}`}
                    title="Collapse or Expand Card"
                    onClick={() =>
                      void runCommandWithFeedback(CommandIds.toggleAgentAside, {
                        ...cardOf(entry),
                        collapsed: true,
                      })
                    }
                  >
                    ✕
                  </button>
                </span>
              );
            }}
          </For>
        </div>
      </div>
    </Show>
  );
}
