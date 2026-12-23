import { ArrowDownToLine, RotateCw, X } from "lucide-solid";
import { createMemo, createSignal, type JSX, Show } from "solid-js";
import type { ClientSession } from "../../bridge";
import { keyHint } from "../../commands/key-hint";
import { runCommandWithFeedback } from "../../commands/registry";
import { CommandIds } from "../../commands/types";
import { dismissNotice, noticesOf, retryChecks, reviewRemote } from "./review-updates";
import "./review-notices.css";

function Notice(props: {
  action: { title: string; icon: JSX.Element; disabled: boolean; busy: boolean; run: () => void };
  text: string;
  detail: string;
  onClose: () => void;
}): JSX.Element {
  return (
    <div class="review-notice" role="status">
      <button
        type="button"
        class="ui-icon-button review-tool"
        title={props.action.title}
        disabled={props.action.disabled || props.action.busy}
        onClick={() => props.action.run()}
      >
        <span class="ui-icon">
          <Show when={props.action.busy} fallback={props.action.icon}>
            <span class="ui-spinner" />
          </Show>
        </span>
      </button>
      <span class="review-notice-text">{props.text}</span>
      <span class="review-notice-detail" title={props.detail}>
        {props.detail.split("\n", 1)[0]}
      </span>
      <button
        type="button"
        class="ui-icon-button review-tool"
        title="Dismiss"
        onClick={() => props.onClose()}
      >
        <span class="ui-icon">
          <X />
        </span>
      </button>
    </div>
  );
}

/** Bars under the review's header: the pull request moved on, or whether it did couldn't be checked. */
export function ReviewNoticeBars(props: {
  session: ClientSession;
  /** The ref the review compares with, or null when it compares with nothing. */
  target: string | null;
}): JSX.Element {
  const notices = createMemo(() => {
    const remote = reviewRemote(props.session);
    return remote === null ? null : noticesOf(remote, props.target);
  });
  const [pulling, setPulling] = createSignal(false);
  const pull = async (): Promise<void> => {
    setPulling(true);
    await runCommandWithFeedback(CommandIds.pullPullRequest);
    setPulling(false);
  };
  return (
    <>
      <Show when={notices()?.pull}>
        {(notice) => (
          <Notice
            action={{
              title: notice().canPull
                ? `Pull New Commits${keyHint(CommandIds.pullPullRequest)}`
                : "Push or rebase your local commits before pulling",
              icon: <ArrowDownToLine />,
              disabled: !notice().canPull,
              busy: pulling(),
              run: () => void pull(),
            }}
            text={notice().text}
            detail=""
            onClose={() => dismissNotice(props.session, props.target, "pull")}
          />
        )}
      </Show>
      <Show when={notices()?.failure}>
        {(notice) => (
          <Notice
            action={{
              title: `Check for Review Updates${keyHint(CommandIds.reviewCheckUpdates)}`,
              icon: <RotateCw />,
              disabled: false,
              busy: notice().checking,
              run: () => retryChecks(props.session),
            }}
            text="Couldn't check for updates"
            detail={notice().reason}
            onClose={() => dismissNotice(props.session, props.target, "failure")}
          />
        )}
      </Show>
    </>
  );
}
