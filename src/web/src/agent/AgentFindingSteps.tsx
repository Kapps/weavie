import { ChevronLeft, ChevronRight } from "lucide-solid";
import { createEffect, For, type JSX, onCleanup, Show } from "solid-js";
import type { ClientSession } from "../bridge";
import { liveKeyHint } from "../commands/keys-live";
import { CommandIds } from "../commands/types";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { unseenFindingRow } from "./finding-navigation";

const STEPS = [
  {
    direction: -1,
    command: CommandIds.previousAgentFinding,
    label: "Previous Finding",
    edge: "First finding",
    icon: ChevronLeft,
  },
  {
    direction: 1,
    command: CommandIds.nextAgentFinding,
    label: "Next Finding",
    edge: "Last finding",
    icon: ChevronRight,
  },
] as const;

/** A findings card's way between its findings: a dot for each, and ‹ › to step. A card of one has neither. */
export function AgentFindingSteps(props: {
  entry: AgentTranscriptEntry;
  session: ClientSession;
  /** The finding shown. */
  index: number;
  titleOf: (member: AgentTranscriptEntry) => string;
  show: (at: number) => void;
}): JSX.Element {
  const rows = () => props.entry.findingRows!;
  const edge = (direction: 1 | -1): boolean =>
    direction < 0 ? props.index === 0 : props.index === rows().length - 1;
  const unseen = (at: number) => unseenFindingRow(props.session, props.entry, at);
  return (
    <Show when={rows().length > 1}>
      <span
        class="agent-finding-dots"
        ref={(strip) => {
          createEffect(() => {
            const dot = strip.children[props.index] as HTMLButtonElement | undefined;
            if (!dot) return;
            // Dot spacing is fixed. Measure its center once the strip has layout.
            let center: number | undefined;
            const resize = new ResizeObserver(([entry]) => {
              const width = entry!.borderBoxSize[0]!.inlineSize;
              if (width === 0) return;
              center ??= dot.offsetLeft + dot.offsetWidth / 2;
              strip.scrollLeft = center - width / 2;
            });
            resize.observe(strip);
            onCleanup(() => resize.disconnect());
          });
        }}
      >
        <For each={rows()}>
          {(member, at) => (
            <button
              type="button"
              class="agent-finding-dot"
              classList={{
                current: at() === props.index,
                unseen: unseen(at()),
                steer: member.afterSteer === true,
              }}
              aria-label={`Finding ${at() + 1}: ${props.titleOf(member)}${unseen(at()) ? ", new" : ""}${member.afterSteer ? ", after your steer" : ""}`}
              aria-current={at() === props.index ? "true" : undefined}
              title={member.afterSteer ? "First finding after your steer" : `Finding ${at() + 1}`}
              onClick={() => props.show(at())}
            />
          )}
        </For>
      </span>
      <For each={STEPS}>
        {(entry) => (
          <button
            type="button"
            class="ui-icon-button"
            disabled={edge(entry.direction)}
            title={edge(entry.direction) ? entry.edge : entry.label + liveKeyHint(entry.command)}
            aria-label={entry.label}
            onClick={() => props.show(props.index + entry.direction)}
          >
            <span class="ui-icon">
              <entry.icon aria-hidden="true" />
            </span>
          </button>
        )}
      </For>
    </Show>
  );
}
