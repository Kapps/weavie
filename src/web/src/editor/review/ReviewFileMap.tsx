import { For, type JSX, Show } from "solid-js";
import { type ReviewOverview, reviewProgress } from "./review-store";

// Past this many files a segment is too thin to see or click.
const MAX_MAPPED_FILES = 200;

/**
 * A bar docked under the review header: one segment per file, filled by the share of it already kept. A review of
 * more than {@link MAX_MAPPED_FILES} files has no map.
 */
export function ReviewFileMap(props: {
  overview: () => ReviewOverview;
  current: () => number | undefined;
  displayPath: (path: string) => string;
  onReveal: (index: number) => void;
}): JSX.Element {
  return (
    <Show when={props.overview().shown.length <= MAX_MAPPED_FILES}>
      <nav class="unified-review-map" aria-label="Review files">
        <For each={props.overview().shown}>
          {(file, index) => {
            const progress = () => reviewProgress(file);
            const percent = () => Math.round(progress().fraction * 100);
            const startsChapter = () =>
              index() > 0 && props.overview().chapters.some((chapter) => chapter.files[0] === file);
            return (
              <button
                type="button"
                class="unified-review-map-file"
                classList={{
                  current: props.current() === index(),
                  "chapter-start": startsChapter(),
                }}
                style={`flex-grow:${progress().total};--reviewed:${percent()}%`}
                title={`${props.displayPath(file.summary().path)} +${file.summary().added} −${file.summary().removed} · ${percent()}% reviewed`}
                aria-current={props.current() === index() ? "true" : undefined}
                onClick={() => props.onReveal(index())}
              />
            );
          }}
        </For>
      </nav>
    </Show>
  );
}
