import { ArrowUp, CircleX } from "lucide-solid";
import { type JSX, Show } from "solid-js";
import type { ClientSession } from "../../bridge";
import { keyHint } from "../../commands/key-hint";
import { CommandIds } from "../../commands/types";
import { FinishReview } from "../pr-comments/FinishReview";
import { prCommentsFor } from "../pr-comments/pr-comments-store";
import { reviewHintsFor } from "../review-hints/review-hints-store";
import { ReviewItemStepper } from "../review-items/ReviewItemStepper";
import { DiffStats } from "./DiffStats";
import { PrStatePill } from "./overview/OverviewTitle";
import { prOverviewFor } from "./overview/overview-data";
import { ReviewOrderSwitch } from "./ReviewOrderSwitch";
import type { ReviewOverview } from "./review-store";

/** What is under review, naming the session once the overview title scrolls away, and the forge's tools for it. */
export function UnifiedReviewHeader(props: {
  overview: () => ReviewOverview;
  session: ClientSession;
  showIdentity: () => boolean;
  onOverview: () => void;
}): JSX.Element {
  const detail = () => prOverviewFor(props.session)?.detail ?? null;
  const failing = () => detail()?.checks.filter((check) => check.state === "failure").length ?? 0;
  const reviewable = () => prCommentsFor(props.session)?.set != null;
  const items = () => reviewable() || (reviewHintsFor(props.session)?.length ?? 0) > 0;
  return (
    <header class="unified-review-header">
      <div class="unified-review-heading">
        <Show
          when={props.showIdentity()}
          fallback={<span class="unified-review-kicker">{props.overview().label || "Review"}</span>}
        >
          <button
            type="button"
            class="ui-icon-button review-tool"
            title={`Show Session Overview${keyHint(CommandIds.reviewOverview)}`}
            aria-label="Overview"
            onClick={() => props.onOverview()}
          >
            <span class="ui-icon">
              <ArrowUp />
            </span>
          </button>
          <Show when={detail()}>
            {(pull) => (
              <span class="unified-review-identity">
                <PrStatePill session={props.session} detail={pull()} />
                <span class="unified-review-identity-title">{pull().title}</span>
                <span class="unified-review-status">#{pull().number}</span>
                <Show when={failing() > 0}>
                  <span
                    class="unified-review-failing"
                    title={`${failing()} check${failing() === 1 ? "" : "s"} failing`}
                  >
                    <span class="ui-icon">
                      <CircleX />
                    </span>
                    {failing()}
                  </span>
                </Show>
              </span>
            )}
          </Show>
        </Show>
        {/* The PR's name takes the counts' room; the overview and each file header still carry them. */}
        <Show when={!props.showIdentity() || detail() === null}>
          <strong>
            {props.overview().files.length} changed file
            {props.overview().files.length === 1 ? "" : "s"}
          </strong>
          <DiffStats added={props.overview().added} removed={props.overview().removed} />
        </Show>
        {/* A git review has a label; an agent's own edits have no chapters. */}
        <Show when={props.overview().label !== "" && props.overview().files.length > 0}>
          <ReviewOrderSwitch overview={props.overview} />
        </Show>
      </div>
      <div class="unified-review-header-actions">
        <Show when={items()}>
          <ReviewItemStepper session={props.session} />
        </Show>
        <Show when={reviewable()}>
          <span class="unified-review-header-rule" />
          <FinishReview session={props.session} />
        </Show>
      </div>
    </header>
  );
}
