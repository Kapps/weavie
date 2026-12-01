import { Minus, Plus } from "lucide-solid";
import { type JSX, Show } from "solid-js";
import { AgentCardToggleContext } from "./agent-row-context";
import { CollapsibleCardContent } from "./CollapsibleCardContent";

/** Every card in the transcript: a head that folds its body, with its actions and the boxed toggle on its edge. */
export function AgentCard(props: {
  /** What the card is called: the toggle's accessible name, and its head when there is no `title`. */
  label: string;
  /** A head richer than the label, such as a finding's id over its sentence. */
  title: JSX.Element | null;
  /** The skin: the class a kind of card styles itself by. */
  class: string;
  collapsed: boolean;
  /** Whether the card shows its head alone, with no divider or body under it. */
  headOnly: boolean;
  /** Whether there is a body to open; a card without one has no toggle. */
  expandable: boolean;
  /** Whether the head wraps to show all of it, rather than ellipsizing on one line. */
  wrapLabel: boolean;
  meta: JSX.Element;
  onToggle: () => void;
  /** The shortcut that toggles this card, as a tooltip suffix; empty when none reaches it. */
  toggleHint: string;
  /** Icon buttons on the head's edge: Open in a tab, Stop, Dismiss, Comment. */
  actions: JSX.Element;
  onOwn: (event: Event) => void;
  data: Record<`data-${string}`, string>;
  ref?: (element: HTMLElement) => void;
  children: JSX.Element;
}): JSX.Element {
  const toggleLabel = () => `${props.collapsed ? "Expand" : "Collapse"} ${props.label}`;
  const head = (): JSX.Element => (
    <>
      <span class="agent-card-label">{props.title ?? props.label}</span>
      {props.meta}
    </>
  );
  return (
    <article
      class={`ui-card agent-card ${props.class}`}
      data-open={props.expandable && !props.collapsed ? "" : undefined}
      {...props.data}
      ref={props.ref}
      onFocusIn={props.onOwn}
      onPointerDown={props.onOwn}
    >
      <div class="agent-card-head">
        <Show
          when={props.expandable}
          fallback={<div class="ui-row ui-row-stack agent-card-toggle">{head()}</div>}
        >
          <button
            type="button"
            class="ui-row agent-card-toggle"
            classList={{ "ui-row-stack": props.wrapLabel }}
            aria-label={toggleLabel()}
            aria-expanded={!props.collapsed}
            title={`${toggleLabel()}${props.toggleHint}`}
            onClick={props.onToggle}
          >
            {head()}
            <span class="agent-card-plus">
              <span class="ui-icon">{props.collapsed ? <Plus /> : <Minus />}</span>
            </span>
          </button>
        </Show>
        {props.actions}
      </div>
      <CollapsibleCardContent collapsed={props.headOnly}>
        <div class="agent-card-body">
          <AgentCardToggleContext.Provider value={props.onToggle}>
            {props.children}
          </AgentCardToggleContext.Provider>
        </div>
      </CollapsibleCardContent>
    </article>
  );
}
