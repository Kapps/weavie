import { FileText, Rows3 } from "lucide-solid";
import { type JSX, Show } from "solid-js";
import { keyHint } from "../../commands/key-hint";
import { runCommandWithFeedback } from "../../commands/registry";
import { CommandIds } from "../../commands/types";
import type { ReviewView } from "../editor-controller";

/** The tab strip's review entry: opens Review Changes, then switches between its unified and file views. */
export function ReviewViewSwitch(props: { view: ReviewView | undefined }): JSX.Element {
  const segment = (target: ReviewView, label: string, icon: JSX.Element) => (
    <button
      type="button"
      classList={{
        "editor-review-segment": true,
        "ui-button": true,
        "editor-review-open": target === "all",
      }}
      aria-label={label}
      aria-pressed={props.view === target}
      title={props.view === target ? label : `${label}${keyHint(CommandIds.reviewSwitchView)}`}
      onClick={() =>
        props.view !== target && void runCommandWithFeedback(CommandIds.reviewSwitchView)
      }
    >
      <span class="ui-icon">{icon}</span>
    </button>
  );
  return (
    <Show
      when={props.view !== undefined}
      fallback={
        <button
          type="button"
          class="editor-review-action editor-review-open ui-button"
          title={`Review Changes${keyHint(CommandIds.reviewOpen)}`}
          onClick={() => void runCommandWithFeedback(CommandIds.reviewOpen)}
        >
          <span class="ui-icon">
            <Rows3 />
          </span>
          Review Changes
        </button>
      }
    >
      <fieldset class="editor-review-action editor-review-switch" aria-label="Review view">
        {segment("all", "All changed files", <Rows3 />)}
        {segment("file", "Single file", <FileText />)}
      </fieldset>
    </Show>
  );
}
