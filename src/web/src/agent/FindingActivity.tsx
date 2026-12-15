import {
  createEffect,
  createMemo,
  For,
  type JSX,
  on,
  onCleanup,
  onMount,
  Show,
  untrack,
} from "solid-js";
import type { ClientSession } from "../bridge";
import { FindingEvidence } from "./FindingEvidence";
import type { FindingEvent, FindingReaders } from "./finding-readers";
import { agentPaneModel } from "./pane-store";
import "./finding-readers.css";

const labels = {
  pin: "Pinned",
  correction: "Corrected",
  saved: "Saved evidence · revision unknown",
};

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
  const { query, setQuery, position, reveal, setReveal } = readers.activity;
  createEffect(readers.activity.restoreSelection);
  const selected = () => readers.selection()?.key;
  const pending = createMemo(() =>
    readers.events().filter((event) => readers.unread().has(event.key)),
  );
  let feed: HTMLDivElement | undefined;
  let previousQuery = query();
  const heading = (key: string) =>
    feed?.querySelector<HTMLElement>(`[data-revision="${CSS.escape(key)}"]`);
  const keys = createMemo((previous: string[]) => {
    const search = query();
    const needle = search.trim().toLowerCase();
    const next = readers
      .entries()
      .filter((event) =>
        [event.id, readers.title(event), event.change].join(" ").toLowerCase().includes(needle),
      )
      .map((event) => event.key)
      .reverse();
    // At the top the browser does not anchor prepends. Search and explicit navigation own their own scroll.
    if (
      feed &&
      search === previousQuery &&
      !untrack(reveal) &&
      previous.length &&
      next[0] !== previous[0] &&
      next.length > previous.length &&
      next.includes(previous[0]!)
    ) {
      const first = heading(previous[0]!);
      if (first && feed.checkVisibility()) {
        const top = first.offsetTop;
        const selection = untrack(readers.selection);
        queueMicrotask(() => {
          if (feed && first.isConnected && readers.selection() === selection && query() === search)
            feed.scrollTop += first.offsetTop - top;
        });
      }
    }
    previousQuery = search;
    return next;
  }, []);
  const open = (event: FindingEvent) => readers.select(event.key);
  const remember = () => {
    if (!feed) return;
    position.first = keys()[0] ?? "";
    position.top = feed.scrollTop;
  };
  onMount(() => {
    // The evidence renders Markdown in a child effect; restore after that content establishes the feed height.
    queueMicrotask(() => {
      if (!feed?.isConnected || reveal() || !position.first) return;
      const previous = heading(position.first)?.parentElement;
      if (previous) feed.scrollTop = previous.offsetTop + position.top;
    });
  });
  createEffect(
    on(reveal, (request) => {
      if (!request) return;
      if (!keys().includes(request.key)) setQuery("");
      queueMicrotask(() => {
        const target = heading(request.key);
        if (!feed || !target?.checkVisibility() || reveal() !== request) return;
        setReveal(null);
        target.focus({ preventScroll: true });
        feed.scrollTop = target.offsetTop;
        remember();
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
              : pending()[0]?.kind === "correction"
                ? "Read correction"
                : "Read new pin"}
          </button>
        </Show>
      </div>
      <div class="finding-feed" ref={feed} onScroll={remember}>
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
                  <span class="ui-row-text">
                    <span class="finding-event-meta ui-row-note">
                      <span>
                        <span class="finding-event-kind" data-kind={event().kind}>
                          {labels[event().kind]}
                        </span>
                        {" · "}
                        {event().id}
                        {event().conversationId
                          ? " · " +
                            (agentPaneModel(props.session)?.conversation(event().conversationId!)
                              ?.summary ?? event().conversationId)
                          : ""}
                      </span>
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
                      <span
                        style={{
                          visibility:
                            event().kind === "saved" ||
                            readers.latest().get(event().blockKey)?.key === key
                              ? "hidden"
                              : "visible",
                        }}
                      >
                        Historical revision
                      </span>
                    </span>
                    <strong class="ui-row-name">{readers.title(event())}</strong>
                  </span>
                </button>
                <Show when={selected() === key}>
                  <div class="finding-reader-body">
                    <Show when={event().kind === "correction" && previous()?.title}>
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
