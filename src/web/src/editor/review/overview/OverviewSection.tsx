import { ChevronRight } from "lucide-solid";
import { type JSX, Show } from "solid-js";

/** One collapsible overview section: a heading that toggles it, then its content. */
export function OverviewSection(props: {
  id: string;
  title: string;
  /** Quiet context after the title, e.g. a count. */
  meta: JSX.Element;
  /** A tool beside the heading, which is itself one button. */
  action: JSX.Element;
  collapsed: boolean;
  onToggle: (collapsed: boolean) => void;
  children: JSX.Element;
}): JSX.Element {
  return (
    <section class="session-overview-section" data-section={props.id}>
      <div class="session-overview-heading-row">
        <button
          type="button"
          class="session-overview-heading"
          aria-expanded={!props.collapsed}
          onClick={() => props.onToggle(!props.collapsed)}
        >
          <span class="ui-icon session-overview-chevron">
            <ChevronRight />
          </span>
          <span class="session-overview-title ui-section-label">{props.title}</span>
          <span class="session-overview-meta">{props.meta}</span>
        </button>
        {props.action}
      </div>
      <Show when={!props.collapsed}>
        <div class="session-overview-body">{props.children}</div>
      </Show>
    </section>
  );
}
