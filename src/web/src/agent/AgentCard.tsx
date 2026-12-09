import { Minus, Plus } from "lucide-solid";
import { type JSX, Show } from "solid-js";
import { AgentCardToggleContext } from "./agent-row-context";
import { CollapsibleCardContent } from "./CollapsibleCardContent";
import { InlineReplyContent, type InlineReplyLayout, ownReplyResize } from "./inline-reply-size";

/** Every card in the transcript: a head that folds its body, with its actions and the boxed toggle on its edge. */
export function AgentCard(props: {
  /** What the card is called: the toggle's accessible name, and its head when there is no `title`. */
  label: string;
  /** A head richer than the label, such as a finding's id over its sentence. */
  title: JSX.Element | null;
  /** Additional header content positioned by the card's skin. */
  subtitle?: JSX.Element;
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
  /** The command the toggle runs, when its tooltip names that rather than Expand or Collapse. */
  toggleName: string | null;
  /** The shortcut that toggles this card, as a tooltip suffix; empty when none reaches it. */
  toggleHint: string;
  /** Icon buttons on the head's edge: Open in a tab, Stop, Dismiss, Comment. */
  actions: JSX.Element;
  onOwn: (event: Event) => void;
  /** Attributes the article carries for its kind: its `data-` markers, and whether it is the current finding. */
  data: Record<`data-${string}`, string> & { "aria-current"?: "true" | undefined };
  ref?: (element: HTMLElement) => void;
  inlineReply?: InlineReplyLayout | undefined;
  footer?: JSX.Element;
  children: JSX.Element;
}): JSX.Element {
  let handle: HTMLButtonElement | undefined;
  const ownResize =
    props.inlineReply &&
    ownReplyResize({
      session: props.inlineReply.session,
      focus: () => {
        if (props.collapsed) props.onToggle();
        queueMicrotask(() => handle?.focus());
      },
    });
  const own = (event: Event) => {
    props.onOwn(event);
    ownResize?.(event);
  };
  const toggleLabel = () => `${props.collapsed ? "Expand" : "Collapse"} ${props.label}`;
  const toggleTitle = () => `${props.toggleName ?? toggleLabel()}${props.toggleHint}`;
  const label = (): JSX.Element => (
    <span class="agent-card-label">{props.title ?? props.label}</span>
  );
  return (
    <article
      class={`ui-card agent-card ${props.class}`}
      classList={{ "agent-inline-reply": !!props.inlineReply }}
      data-open={props.expandable && !props.collapsed ? "" : undefined}
      {...props.data}
      ref={props.ref}
      onFocusIn={own}
      onPointerDown={own}
    >
      <div class="agent-card-head">
        <Show
          when={props.expandable}
          fallback={<div class="ui-row ui-row-stack agent-card-toggle">{label()}</div>}
        >
          <button
            type="button"
            class="ui-row agent-card-toggle"
            classList={{ "ui-row-stack": props.wrapLabel }}
            aria-label={toggleLabel()}
            aria-expanded={!props.collapsed}
            title={toggleTitle()}
            onClick={props.onToggle}
          >
            {label()}
          </button>
        </Show>
        <span class="agent-card-meta">{props.meta}</span>
        {/* The head's own toggle names the card for keyboards and readers; this box is its edge for the pointer. */}
        <Show when={props.expandable}>
          <button
            type="button"
            class="agent-card-plus"
            tabIndex={-1}
            aria-hidden="true"
            title={toggleTitle()}
            onClick={props.onToggle}
          >
            <span class="ui-icon">{props.collapsed ? <Plus /> : <Minus />}</span>
          </button>
        </Show>
        {props.actions}
        {props.subtitle}
      </div>
      <CollapsibleCardContent collapsed={props.headOnly}>
        <div class="agent-card-body">
          <AgentCardToggleContext.Provider value={props.onToggle}>
            <Show
              when={props.inlineReply}
              fallback={
                <>
                  {props.children}
                  {props.footer}
                </>
              }
            >
              {(layout) => (
                <InlineReplyContent
                  layout={layout()}
                  collapsed={props.collapsed}
                  bindHandle={(element) => {
                    handle = element;
                  }}
                  footer={props.footer}
                >
                  {props.children}
                </InlineReplyContent>
              )}
            </Show>
          </AgentCardToggleContext.Provider>
        </div>
      </CollapsibleCardContent>
    </article>
  );
}
