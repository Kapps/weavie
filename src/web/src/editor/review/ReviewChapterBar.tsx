import { ChevronLeft, ChevronRight } from "lucide-solid";
import { type JSX, Show } from "solid-js";
import { keyHint } from "../../commands/key-hint";
import { runCommandWithFeedback } from "../../commands/registry";
import { CommandIds } from "../../commands/types";
import { ChapterKeep } from "./ReviewChapterHeading";
import type { ChapterGroup } from "./review-chapters";
import type { ReviewFileView } from "./review-store";

/** The chapter being read, kept in view under the file map while its files scroll. */
export function ReviewChapterBar(props: {
  chapter: () => ChapterGroup<ReviewFileView> | undefined;
  count: () => number;
  follows: (id: number) => boolean;
}): JSX.Element {
  return (
    <Show when={props.chapter()} keyed>
      {(chapter) => (
        <div class="review-chapter-bar">
          <Show when={chapter.number > 0}>
            <span class="ui-stepper">
              <button
                type="button"
                title={`Previous Chapter${keyHint(CommandIds.reviewPrevChapter)}`}
                onClick={() => void runCommandWithFeedback(CommandIds.reviewPrevChapter)}
              >
                <ChevronLeft />
              </button>
              {chapter.number} / {props.count()}
              <button
                type="button"
                title={`Next Chapter${keyHint(CommandIds.reviewNextChapter)}`}
                onClick={() => void runCommandWithFeedback(CommandIds.reviewNextChapter)}
              >
                <ChevronRight />
              </button>
            </span>
          </Show>
          <span class="review-chapter-bar-title">{chapter.title}</span>
          <ChapterKeep chapter={chapter} follows={props.follows(chapter.id)} />
        </div>
      )}
    </Show>
  );
}
