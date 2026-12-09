import { For, type JSX, Show } from "solid-js";
import { keyHint } from "../../commands/key-hint";
import { runCommandWithFeedback } from "../../commands/registry";
import { CommandIds } from "../../commands/types";
import type { ChapterGroup } from "./review-chapters";
import type { ReviewFileView } from "./review-store";

/** How many of a chapter's files have nothing left to review. */
export const chapterReviewed = (chapter: ChapterGroup<ReviewFileView>): number =>
  chapter.files.filter((file) => file.loaded() && !file.pending()).length;

/** A chapter's reviewed count and its Keep Chapter. */
export function ChapterKeep(props: { chapter: ChapterGroup<ReviewFileView> }): JSX.Element {
  const reviewed = () => chapterReviewed(props.chapter);
  return (
    <>
      <span class="review-chapter-count">
        {reviewed()}/{props.chapter.files.length}
      </span>
      <button
        type="button"
        class="ui-button"
        disabled={
          reviewed() === props.chapter.files.length ||
          props.chapter.files.some((file) => !file.loaded())
        }
        title={`Keep Chapter${keyHint(CommandIds.reviewKeepChapter)}`}
        onClick={() =>
          void runCommandWithFeedback(CommandIds.reviewKeepChapter, { chapter: props.chapter.id })
        }
      >
        Keep Chapter
      </button>
    </>
  );
}

/** What to know before a chapter's diffs: its title, pre-read, and the concepts it builds on. */
export function ReviewChapterHeading(props: {
  chapter: ChapterGroup<ReviewFileView>;
  /** Why Walk Through can't run here, or empty. */
  walkRefusal: () => string;
  onChapter: (number: number) => void;
}): JSX.Element {
  return (
    <div class="review-chapter-heading ui-prose">
      <div class="review-chapter-title">
        <Show when={props.chapter.number > 0}>
          <span class="review-chapter-number">{props.chapter.number}</span>
        </Show>
        <h2>{props.chapter.title}</h2>
        <ChapterKeep chapter={props.chapter} />
      </div>
      <For
        each={props.chapter.brief
          .trim()
          .split(/\n\s*\n/)
          .filter(Boolean)}
      >
        {(paragraph) => <p class="review-chapter-brief">{paragraph}</p>}
      </For>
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
              <button
                type="button"
                class="ui-button"
                disabled={props.walkRefusal() !== ""}
                title={props.walkRefusal() || "Walk Through Concept"}
                onClick={() =>
                  void runCommandWithFeedback(CommandIds.reviewWalkThroughConcept, {
                    chapter: props.chapter.id,
                    concept: concept.name,
                  })
                }
              >
                Walk Through
              </button>
            </div>
          )}
        </For>
      </Show>
    </div>
  );
}
