import { type JSX, Show } from "solid-js";
import type { ClientSession } from "../../../bridge";
import { pullRequestStatus } from "../../../chrome/pull-request-store";
import { openUrlExternal } from "../../../terminal/terminal-links";
import { Avatar } from "../../pr-comments/PrCommentItem";
import { RelativeTime } from "../../RelativeTime";
import { reviewRemote } from "../review-updates";
import type { PrDetail } from "./overview-data";

/** The PR's state as a pill, e.g. "Open" or "Draft". */
export function PrStatePill(props: { session: ClientSession; detail: PrDetail }): JSX.Element {
  const state = () => pullRequestStatus(props.session)?.pullRequest?.state ?? "open";
  const label = () => (props.detail.isDraft && state() === "open" ? "draft" : (state() as string));
  return (
    <span class={`ui-badge session-overview-pill session-overview-pill-${label()}`}>{label()}</span>
  );
}

/** The session's name: its PR (title, state, author, branches, the commit under review) or its branch. */
export function OverviewTitle(props: {
  session: ClientSession;
  detail: PrDetail | null;
  /** Receives the title line. */
  ref: (element: HTMLElement) => void;
}): JSX.Element {
  const branch = (): string => {
    const status = pullRequestStatus(props.session);
    return status === null ? "" : (status.branch ?? "detached HEAD");
  };
  return (
    <header class="session-overview-top">
      <Show
        when={props.detail}
        fallback={
          <div class="session-overview-name">
            <h1 class="session-overview-branch" ref={props.ref}>
              {branch()}
            </h1>
            <div class="session-overview-byline">
              <span class="ui-badge session-overview-pill session-overview-pill-none">
                No pull request
              </span>
            </div>
          </div>
        }
      >
        {(detail) => (
          <div class="session-overview-name">
            <h1 class="session-overview-pr-title" ref={props.ref}>
              {detail().title}{" "}
              <button
                type="button"
                class="session-overview-number"
                title={`Open #${detail().number} on GitHub — ${detail().url}`}
                onClick={() => openUrlExternal(detail().url)}
              >
                #{detail().number}
              </button>
            </h1>
            <div class="session-overview-byline">
              <PrStatePill session={props.session} detail={detail()} />
              <span class="ui-icon">
                <Avatar user={detail().author} />
              </span>
              <span class="session-overview-author">{detail().author.login}</span>
              <span>
                wants to merge <code class="session-overview-ref">{detail().headRef}</code> into{" "}
                <code class="session-overview-ref">{detail().baseRef}</code>
              </span>
              <Show when={detail().createdAt !== ""}>
                <span>
                  · opened <RelativeTime seconds={Date.parse(detail().createdAt) / 1000} />
                </span>
              </Show>
              <Show when={reviewRemote(props.session)?.sync?.revision}>
                {(revision) => (
                  <span>
                    ·{" "}
                    <code class="session-overview-sha" title={`Reviewing ${revision()}`}>
                      {revision().slice(0, 7)}
                    </code>
                  </span>
                )}
              </Show>
            </div>
          </div>
        )}
      </Show>
    </header>
  );
}
