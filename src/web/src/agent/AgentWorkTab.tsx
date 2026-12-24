import { type Accessor, type JSX, onCleanup, onMount, Show, splitProps } from "solid-js";

/** A read-only tab over one piece of background work, following it live, with a notice once it is unlisted. */
export function WorkTabFrame<T>(props: {
  item: T | undefined;
  gone: string;
  bind(element: HTMLElement): () => void;
  children: (item: Accessor<T>) => JSX.Element;
}): JSX.Element {
  let host!: HTMLDivElement;
  onMount(() => onCleanup(props.bind(host)));
  return (
    <div class="editor-agent-view agent-body" data-kind="editor" tabindex="0" ref={host}>
      <Show when={props.item} fallback={<div class="editor-plan-notice">{props.gone}</div>}>
        {(item) => props.children(item as Accessor<T>)}
      </Show>
    </div>
  );
}

/** The work's entry: its label, a spinner while it runs, its status, then its body. */
export function WorkEntry(
  props: {
    label: string;
    running: boolean;
    failed: boolean;
    status: string;
    children: JSX.Element;
  } & JSX.HTMLAttributes<HTMLElement>,
): JSX.Element {
  const [own, rest] = splitProps(props, ["label", "running", "failed", "status", "children"]);
  return (
    <article
      {...rest}
      class={`agent-entry agent-entry-task agent-tone-${own.failed ? "error" : "assistant"}`}
    >
      <div class="agent-entry-head">
        <span class="agent-entry-label">{own.label}</span>
        <Show when={own.running}>
          <span class="ui-icon">
            <span class="agent-working-spinner" aria-hidden="true" />
          </span>
        </Show>
        <small class="agent-entry-status">{own.status}</small>
      </div>
      <div class="agent-entry-main">{own.children}</div>
    </article>
  );
}

/** One fact of the work's facts list, drawn only when it has a value. */
export function WorkFact(props: {
  term: string;
  value: JSX.Element | null | undefined;
}): JSX.Element {
  return (
    <Show when={props.value !== null && props.value !== undefined && props.value !== ""}>
      <dt>{props.term}</dt>
      <dd>{props.value}</dd>
    </Show>
  );
}
