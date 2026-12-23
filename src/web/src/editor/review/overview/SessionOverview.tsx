import { GitCompare } from "lucide-solid";
import { type JSX, Show } from "solid-js";
import { AgentMarkdown } from "../../../agent/AgentMarkdown";
import type { ClientSession } from "../../../bridge";
import { keyHint } from "../../../commands/key-hint";
import { runCommandWithFeedback } from "../../../commands/registry";
import { CommandIds } from "../../../commands/types";
import { DiffStats } from "../DiffStats";
import { ReviewFileTree } from "../ReviewFileTree";
import {
  canCloseReview,
  type ReviewBase,
  type ReviewFileView,
  type ReviewOverview,
} from "../review-store";
import { isReviewed } from "../review-tree";
import { reviewRemote } from "../review-updates";
import { OverviewConversation } from "./OverviewConversation";
import { checksSummary, OverviewChecks, OverviewCommits, OverviewReviewers } from "./OverviewLists";
import { OverviewSection } from "./OverviewSection";
import { OverviewTitle } from "./OverviewTitle";
import { sectionCollapsed, setSectionCollapsed } from "./overview-collapse";
import { prOverviewFor, reviewCommitsFor } from "./overview-data";
import "./overview.css";

/** Opens the whole branch's review, unless that is the one open. */
function ReviewBranch(props: { session: ClientSession }): JSX.Element {
  return (
    <Show when={reviewCommitsFor(props.session)?.wholeBranch !== true}>
      <button
        type="button"
        class="ui-icon-button review-tool"
        title={`Review Branch${keyHint(CommandIds.diffAgainstBranchBase)}`}
        onClick={() => void runCommandWithFeedback(CommandIds.diffAgainstBranchBase)}
      >
        <span class="ui-icon">
          <GitCompare />
        </span>
      </button>
    </Show>
  );
}

/** What a git review compares, and whether its remote branch is being fetched. */
function ComparedWith(props: { session: ClientSession; base: ReviewBase }): JSX.Element {
  const fetching = () => {
    const fetch = reviewRemote(props.session)?.base;
    return fetch?.target === props.base.target && fetch.fetch === "fetching";
  };
  return (
    <>
      <span>· working tree vs {props.base.target}</span>
      <code class="session-overview-sha" title={`Merge base with ${props.base.target}`}>
        {props.base.commit.slice(0, 7)}
      </code>
      <Show when={fetching()}>
        <span class="ui-icon" title={`Fetching ${props.base.target}`}>
          <span class="ui-spinner" />
        </span>
      </Show>
    </>
  );
}

/**
 * The top of a session's review: what the session is (its PR or branch), the PR's discussion and checks, the branch's
 * commits (dimmed where the review doesn't span them), and its changed files, which lead straight into the diffs below.
 */
export function SessionOverview(props: {
  session: ClientSession;
  overview: () => ReviewOverview;
  files: () => ReviewFileView[];
  current: () => number | undefined;
  displayPath: (path: string) => string;
  onChoose: (path: string) => void;
  onChapter: (id: number) => void;
  setForSession: (session: ClientSession, section: string, collapsed: boolean) => void;
  ref: (element: HTMLElement) => void;
  titleRef: (element: HTMLElement) => void;
}): JSX.Element {
  const pr = () => prOverviewFor(props.session);
  const detail = () => pr()?.detail ?? null;
  // Without a review open there's nothing for a commit to fall outside of.
  const reviewing = () => canCloseReview(props.overview());
  const commits = () => {
    const value = reviewCommitsFor(props.session);
    return value === null || (value.commits.length === 0 && value.error === null) ? null : value;
  };
  // Meta is a thunk so the heading's counts stay live; the section itself is created once.
  const section = (id: string, title: string, meta: () => JSX.Element, body: () => JSX.Element) => (
    <OverviewSection
      id={id}
      title={title}
      meta={meta()}
      action={id === "changes" ? <ReviewBranch session={props.session} /> : null}
      collapsed={sectionCollapsed(props.overview(), id)}
      onToggle={(collapsed) =>
        setSectionCollapsed(props.session, id, collapsed, props.setForSession)
      }
    >
      {body()}
    </OverviewSection>
  );
  const commitsSection = () =>
    section(
      "commits",
      "Commits",
      () => {
        const all = commits()?.commits ?? [];
        const spanned = all.filter((commit) => commit.inReview).length;
        return !reviewing() || spanned === all.length
          ? all.length
          : `${spanned} of ${all.length} in this review`;
      },
      () => (
        <>
          <Show when={commits()?.error}>
            {(error) => <p class="session-overview-error">{error()}</p>}
          </Show>
          <OverviewCommits commits={commits()?.commits ?? []} reviewing={reviewing()} />
        </>
      ),
    );
  const all = () => props.overview().files;
  const reviewed = () => all().filter(isReviewed).length;
  return (
    <div class="session-overview" ref={props.ref}>
      <OverviewTitle session={props.session} detail={detail()} ref={props.titleRef} />
      <Show when={pr()?.error}>{(error) => <p class="session-overview-error">{error()}</p>}</Show>
      <Show when={detail() !== null || commits() !== null}>
        <div class="session-overview-columns">
          <div class="session-overview-main">
            <Show when={detail()} fallback={commitsSection()}>
              {(pull) => (
                <>
                  <Show when={pull().body.trim() !== ""}>
                    {section(
                      "description",
                      "Description",
                      () => null,
                      () => (
                        <div class="session-overview-description">
                          <AgentMarkdown
                            attachable={false}
                            cacheKey={pull()}
                            content={pull().body}
                            flavor="github"
                            renderMermaid={false}
                            session={props.session}
                          />
                        </div>
                      ),
                    )}
                  </Show>
                  {section(
                    "conversation",
                    "Conversation",
                    () => pull().conversation.length,
                    () => (
                      <OverviewConversation session={props.session} detail={pull()} />
                    ),
                  )}
                </>
              )}
            </Show>
          </div>
          <Show when={detail()}>
            {(pull) => (
              <aside class="session-overview-side">
                {section(
                  "checks",
                  "Checks",
                  () => checksSummary(pull()),
                  () => (
                    <OverviewChecks detail={pull()} />
                  ),
                )}
                {section(
                  "reviewers",
                  "Reviewers",
                  () => null,
                  () => (
                    <OverviewReviewers detail={pull()} />
                  ),
                )}
                <Show when={commits() !== null}>{commitsSection()}</Show>
              </aside>
            )}
          </Show>
        </div>
      </Show>
      {section(
        "changes",
        "Changes",
        () => (
          <>
            {all().length} file{all().length === 1 ? "" : "s"}
            <DiffStats added={props.overview().added} removed={props.overview().removed} />
            <Show when={all().length > 0}>
              <span>
                · {reviewed()} of {all().length} reviewed
              </span>
            </Show>
            <Show when={props.overview().base} fallback={<span>· agent edits</span>}>
              {(base) => <ComparedWith session={props.session} base={base()} />}
            </Show>
          </>
        ),
        () => (
          <Show
            when={all().length > 0}
            fallback={<p class="session-overview-empty">Nothing to review yet.</p>}
          >
            <ReviewFileTree
              overview={props.overview}
              files={props.files}
              current={props.current}
              displayPath={props.displayPath}
              onChoose={props.onChoose}
              onChapter={props.onChapter}
            />
          </Show>
        ),
      )}
    </div>
  );
}
