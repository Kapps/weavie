import { MessageSquare } from "lucide-solid";
import type { JSX } from "solid-js";
import { liveKeyHint } from "../commands/keys-live";

/** Opens the shared comment box for a whole item. */
export function CommentButton(props: {
  name: string;
  command: string;
  unavailable: string | null;
  ref: (button: HTMLButtonElement) => void;
  onClick: () => void;
}): JSX.Element {
  return (
    <button
      type="button"
      class="ui-icon-button"
      disabled={props.unavailable !== null}
      title={props.unavailable ?? props.name + liveKeyHint(props.command)}
      aria-label={props.name}
      aria-haspopup="dialog"
      aria-expanded="false"
      ref={props.ref}
      onClick={props.onClick}
    >
      <span class="ui-icon">
        <MessageSquare aria-hidden="true" />
      </span>
    </button>
  );
}
