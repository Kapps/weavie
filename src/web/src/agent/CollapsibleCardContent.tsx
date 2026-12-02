import { createMemo, type JSX, Show } from "solid-js";

/** Content that folds to no height, and leaves focus and the accessibility tree, while collapsed. It is built the
 * first time it opens and kept, so a card that starts closed costs nothing and still folds both ways. */
export function CollapsibleCardContent(props: {
  collapsed: boolean;
  children: JSX.Element;
}): JSX.Element {
  const opened = createMemo((was: boolean) => was || !props.collapsed, false);
  return (
    <div
      class="agent-card-content"
      classList={{ collapsed: props.collapsed }}
      inert={props.collapsed}
      aria-hidden={props.collapsed}
    >
      <div>
        <Show when={opened()}>{props.children}</Show>
      </div>
    </div>
  );
}
