import { type JSX, Show, type Signal } from "solid-js";
import type { ClientSession } from "../bridge";
import { createHeightResize } from "../chrome/height-resize";
import { liveKeyHint } from "../commands/keys-live";
import { registerCapturedCommand } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { ownedTarget, ownOnFocus } from "./agent-command-owner";
import "./inline-reply-size.css";

export interface InlineReplyLayout {
  session: ClientSession;
  height: Signal<number | null>;
}

const context = "agentResizableReplyOwned";
interface ResizeTarget {
  session: ClientSession;
  focus: () => void;
}
registerCapturedCommand(CommandIds.resizeInlineReply, ({ session }) => {
  const target = ownedTarget<ResizeTarget>(context);
  return () => {
    if (!target || target.session !== session) return false;
    target.focus();
  };
});

export const ownReplyResize = (target: ResizeTarget) => ownOnFocus(context, () => target);

/** The transcript scrolls independently of the card's head, follow-up controls and bottom edge. */
export function InlineReplyContent(props: {
  layout: InlineReplyLayout;
  collapsed: boolean;
  bindHandle: (element: HTMLButtonElement) => void;
  footer: JSX.Element;
  children: JSX.Element;
}): JSX.Element {
  let body!: HTMLDivElement;
  const resize = createHeightResize({
    measure: () => body.getBoundingClientRect().height,
    saved: () => props.layout.height[0](),
    save: (size) => props.layout.height[1](size),
    minimum: 40,
  });
  const height = () => (props.collapsed ? null : resize.height());
  return (
    <>
      <div
        ref={body}
        class="inline-reply-body agent-body"
        style={{ height: height() === null ? undefined : `${height()}px` }}
        data-sized={height() === null ? undefined : ""}
      >
        {props.children}
      </div>
      {props.footer}
      <Show when={!props.collapsed}>
        <resize.Handle
          bind={props.bindHandle}
          label="Resize Inline Reply"
          hint={liveKeyHint(CommandIds.resizeInlineReply)}
        />
      </Show>
    </>
  );
}
