import {
  createEffect,
  createMemo,
  createSignal,
  For,
  type JSX,
  on,
  onCleanup,
  Show,
} from "solid-js";
import type { ClientSession } from "../bridge";
import { FindingEvidence } from "./FindingEvidence";
import type { FindingEvent, FindingReaders } from "./finding-readers";
import { agentPaneModel } from "./pane-store";
import "./finding-readers.css";

export default function FindingActivity(props: {
  session: ClientSession;
  bind: (node: HTMLElement) => () => void;
}): JSX.Element {
  return (
    <section
      ref={(node) => onCleanup(props.bind(node))}
      tabindex="-1"
      class="finding-activity"
      aria-label="Finding activity"
    >
      <Show when={agentPaneModel(props.session)?.readers} keyed>
        {(readers) => <Feed readers={readers} session={props.session} />}
      </Show>
    </section>
  );
}

function Feed(props: { readers: FindingReaders; session: ClientSession }): JSX.Element {
  const readers = props.readers;
  const [query, setQuery] = createSignal("");
  const selected = () => readers.selection()?.key;
  const pending = createMemo(() =>
    readers.events().filter((event) => readers.unread().has(event.key)),
  );
  let feed: HTMLDivElement | undefined;
  const keys = createMemo((previous: string[]) => {
    const search = query().trim().toLowerCase();
    const next = readers
      .events()
      .filter((event) =>
        [event.id, readers.title(event), event.change].join(" ").toLowerCase().includes(search),
      )
      .map((event) => event.key)
      .reverse();
    // At scrollTop zero the browser does not anchor a prepend. Keep the first existing row at its reading position.
    if (
      feed &&
      previous.length &&
      next.length > previous.length &&
      next[0] !== previous[0] &&
      next.includes(previous[0]!)
    ) {
      const scroller = feed;
      const first = scroller.firstElementChild;
      if (first && scroller.checkVisibility()) {
        const top = first.getBoundingClientRect().top;
        queueMicrotask(() => {
          if (first.isConnected) scroller.scrollTop += first.getBoundingClientRect().top - top;
        });
      }
    }
    return next;
  }, []);
  const open = (event: FindingEvent) => readers.select(event.key);
  createEffect(
    on(readers.selection, (selection) => {
      if (!selection) return;
      if (!keys().includes(selection.key)) setQuery("");
      queueMicrotask(() => {
        const target = feed?.querySelector<HTMLElement>(
          `[data-revision="${CSS.escape(selection.key)}"]`,
        );
        if (!feed || !target?.checkVisibility()) return;
        target.focus({ preventScroll: true });
        const offset = target.getBoundingClientRect().top - feed.getBoundingClientRect().top;
        feed.scrollTop += offset;
      });
    }),
  );
  return (
    <>
      <div class="finding-reader-bar">
        <input
          class="ui-field"
          type="search"
          aria-label="Find a finding"
          placeholder="Find a finding…"
          value={query()}
          onInput={(e) => setQuery(e.currentTarget.value)}
        />
        <Show when={pending().length}>
          <button type="button" class="ui-button" onClick={() => open(pending()[0]!)}>
            {pending().length > 1
              ? `Review ${pending().length} changes`
              : pending()[0]?.change != null
                ? "Read correction"
                : "Read new pin"}
          </button>
        </Show>
      </div>
      <div class="finding-feed" ref={feed}>
        <For each={keys()} fallback={<p>{query() ? "No matching findings" : "No findings yet"}</p>}>
          {(key) => {
            const event = createMemo(() => readers.byKey().get(key)!);
            const previous = () => {
              const events = readers.events();
              const at = events.findIndex((e) => e.key === key);
              return events.slice(0, at).findLast((e) => e.blockKey === event().blockKey);
            };
            return (
              <article class="finding-event">
                <button
                  class="ui-row ui-row-stack"
                  type="button"
                  data-revision={key}
                  aria-expanded={selected() === key}
                  onClick={() => open(event())}
                >
                  <span class="finding-event-meta">
                    {event().change === null ? "Pinned" : "Corrected"} · {event().id}
                    {event().conversationId
                      ? " · " +
                        (agentPaneModel(props.session)?.conversation(event().conversationId!)
                          ?.summary ?? event().conversationId)
                      : ""}
                    <Show when={event().time}>
                      {(time) => (
                        <time dateTime={new Date(time()).toISOString()}>
                          {new Date(time()).toLocaleTimeString([], {
                            hour: "2-digit",
                            minute: "2-digit",
                          })}
                        </time>
                      )}
                    </Show>
                  </span>
                  <strong class="ui-row-name">{readers.title(event())}</strong>
                </button>
                <Show when={selected() === key}>
                  <div class="finding-reader-body">
                    <Show when={event().change !== null && previous()?.title}>
                      {(before) => (
                        <div class="finding-before">
                          <span class="ui-section-label">Before</span> <span>{before()}</span>
                        </div>
                      )}
                    </Show>
                    <FindingEvidence
                      readers={readers}
                      event={event()}
                      surface="activity"
                      session={props.session}
                    />
                  </div>
                </Show>
              </article>
            );
          }}
        </For>
      </div>
    </>
  );
}
