import { For, type JSX, Show } from "solid-js";
import type { ClientSession } from "../../bridge";
import { keyHint } from "../../commands/key-hint";
import { runCommandWithFeedback } from "../../commands/registry";
import { CommandIds } from "../../commands/types";
import { ConceptWalkthroughButton } from "./ConceptWalkthroughButton";
import type { ChapterGroup } from "./review-chapters";
import type { ReviewFileView } from "./review-store";

/** How many of a chapter's files have nothing left to review. */
export const chapterReviewed = (chapter: ChapterGroup<ReviewFileView>): number =>
  chapter.files.filter((file) => file.loaded() && !file.pending()).length;

/** Whether every file of a chapter is loaded with nothing left to review. */
export const chapterSettled = (chapter: ChapterGroup<ReviewFileView>): boolean =>
  chapterReviewed(chapter) === chapter.files.length;

/** A chapter's reviewed count and its Keep Chapter, which is Next Chapter once it is settled and one follows. */
export function ChapterKeep(props: {
  chapter: ChapterGroup<ReviewFileView>;
  follows: boolean;
}): JSX.Element {
  const onward = () => props.follows && chapterSettled(props.chapter);
  const command = () => (onward() ? CommandIds.reviewNextChapter : CommandIds.reviewKeepChapter);
  const label = () => (onward() ? "Next Chapter" : "Keep Chapter");
  return (
    <>
      <span class="review-chapter-count">
        {chapterReviewed(props.chapter)}/{props.chapter.files.length}
      </span>
      <button
        type="button"
        class="ui-button"
        disabled={
          !onward() &&
          (chapterSettled(props.chapter) || props.chapter.files.some((file) => !file.loaded()))
        }
        title={`${label()}${keyHint(command())}`}
        onClick={() => void runCommandWithFeedback(command(), { chapter: props.chapter.id })}
      >
        {label()}
      </button>
    </>
  );
}

/** What to know before a chapter's diffs: its title, pre-read, and the concepts it builds on. */
export function ReviewChapterHeading(props: {
  chapter: ChapterGroup<ReviewFileView>;
  follows: boolean;
  session: ClientSession;
  onChapter: (number: number) => void;
}): JSX.Element {
  return (
    <div class="review-chapter-heading">
      <div class="review-chapter-title">
        <Show when={props.chapter.number > 0}>
          <span class="review-chapter-number">{props.chapter.number}</span>
        </Show>
        <h2>{props.chapter.title}</h2>
        <ChapterKeep chapter={props.chapter} follows={props.follows} />
      </div>
      <Show when={props.chapter.brief !== ""}>
        <p class="review-chapter-brief">{props.chapter.brief}</p>
      </Show>
      <Show when={props.chapter.concepts.length > 0}>
        <div class="ui-section-label">Builds on</div>
        <For each={props.chapter.concepts}>
          {(concept) => (
            <div class="review-chapter-concept">
              <span class="review-chapter-concept-name">{concept.name}</span>
              <span class="review-chapter-concept-what">{concept.what}</span>
              <Show when={concept.from > 0}>
                <button
                  type="button"
                  class="ui-button"
                  onClick={() => props.onChapter(concept.from)}
                >
                  Chapter {concept.from}
                </button>
              </Show>
              <ConceptWalkthroughButton
                session={props.session}
                chapter={props.chapter.id}
                concept={concept}
              />
            </div>
          )}
        </For>
      </Show>
    </div>
  );
}
