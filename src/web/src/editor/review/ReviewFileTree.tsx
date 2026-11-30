import { ChevronDown, ChevronRight } from "lucide-solid";
import { createMemo, createSignal, Index, type JSX, Show } from "solid-js";
import { PathTreeRowLabel } from "../../files/PathTreeRowLabel";
import {
  buildPathTree,
  compactPathTree,
  type PathTreeNode,
  pathAncestorKeys,
} from "../../files/path-tree";
import { nextIndex } from "../../list-navigation";
import { DiffStats } from "./DiffStats";
import { chapterReviewed } from "./ReviewChapterHeading";
import { ReviewedMark } from "./ReviewedMark";
import type { ChapterGroup } from "./review-chapters";
import type { ReviewFileView, ReviewOverview } from "./review-store";
import { createFoldableTree, isReviewed } from "./review-tree";

const CHAPTER = "chapter:";

/**
 * The review's changed files above the diffs: a folder tree, or its chapters, each opening to its files in reading
 * order. Choosing a file or a chapter jumps the review to it.
 */
export function ReviewFileTree(props: {
  overview: () => ReviewOverview;
  /** The files on screen, which `current` indexes. */
  files: () => ReviewFileView[];
  current: () => number | undefined;
  displayPath: (path: string) => string;
  onChoose: (path: string) => void;
  onChapter: (id: number) => void;
}): JSX.Element {
  const chapters = () => props.overview().chapters;
  const chapterOf = (key: string): ChapterGroup<ReviewFileView> | undefined =>
    key.startsWith(CHAPTER)
      ? chapters().find((chapter) => `${CHAPTER}${chapter.id}` === key)
      : undefined;
  const tree = createMemo((): PathTreeNode<ReviewFileView>[] =>
    chapters().length === 0
      ? compactPathTree(
          buildPathTree(
            props
              .files()
              .map((file) => ({ path: props.displayPath(file.summary().path), value: file })),
          ),
        )
      : chapters().map((chapter) => ({
          kind: "directory",
          name: chapter.title,
          key: `${CHAPTER}${chapter.id}`,
          children: chapter.files.map((file) => ({
            kind: "file",
            name: props.displayPath(file.summary().path),
            key: `${CHAPTER}${chapter.id}/${file.summary().path}`,
            value: file,
          })),
        })),
  );
  const { expanded, rows, activate, fold } = createFoldableTree(
    tree,
    (file) => props.onChoose(file.summary().path),
    () => chapters().length === 0,
  );
  // A chapter row jumps to its chapter and opens; its twisty and the arrow keys fold it.
  const choose = (node: PathTreeNode<ReviewFileView>): void => {
    const chapter = chapterOf(node.key);
    if (chapter === undefined || !expanded().has(node.key)) activate(node);
    if (chapter !== undefined) props.onChapter(chapter.id);
  };
  const totals = (node: PathTreeNode<ReviewFileView>): { added: number; removed: number } => {
    if (node.kind === "file") return node.value.summary();
    return node.children
      .map(totals)
      .reduce(
        (sum, child) => ({ added: sum.added + child.added, removed: sum.removed + child.removed }),
        { added: 0, removed: 0 },
      );
  };

  // One row takes the tab stop; the arrows move it, as in any tree.
  const [focused, setFocused] = createSignal(0);
  const buttons: HTMLButtonElement[] = [];
  const focusRow = (index: number): void => {
    setFocused(index);
    buttons[index]?.focus();
  };
  const onKeyDown = (event: KeyboardEvent, index: number): void => {
    const node = rows()[index]!.node;
    const count = rows().length;
    const moves: Record<string, () => number> = {
      ArrowDown: () => nextIndex(index, 1, count, "clamp"),
      ArrowUp: () => nextIndex(index, -1, count, "clamp"),
      Home: () => 0,
      End: () => count - 1,
      ArrowLeft: () =>
        rows().findIndex((row) => row.node.key === pathAncestorKeys(node.key).at(-1)),
    };
    if (event.key === "Enter" || event.key === " ") choose(node);
    else if (!fold(node, event.key)) {
      const to = moves[event.key]?.() ?? -1;
      if (to < 0) return;
      focusRow(to);
    }
    event.preventDefault();
    event.stopPropagation();
  };

  return (
    <div class="unified-review-tree" role="tree" aria-label="Changed files">
      <Index each={rows()}>
        {(row, index) => {
          const node = () => row().node;
          const file = () => {
            const value = node();
            return value.kind === "file" ? value.value : undefined;
          };
          const chapter = () => chapterOf(node().key);
          const current = () =>
            file() !== undefined && props.files().indexOf(file()!) === props.current();
          const reviewed = () =>
            chapter() === undefined
              ? file() !== undefined && isReviewed(file()!)
              : chapterReviewed(chapter()!) === chapter()!.files.length;
          const directory = () => node().kind === "directory";
          const open = () => expanded().has(node().key);
          return (
            <button
              type="button"
              role="treeitem"
              class="unified-review-tree-row file-tree-row ui-row ui-row-compact"
              classList={{
                dir: directory(),
                chapter: chapter() !== undefined,
                current:
                  current() ||
                  (chapter() !== undefined &&
                    props.overview().order === "chapter" &&
                    chapter()!.id === props.overview().shownChapter),
                reviewed: reviewed(),
              }}
              style={`--depth:${row().depth}`}
              title={chapter()?.brief || (file()?.summary().path ?? node().key)}
              aria-expanded={directory() ? open() : undefined}
              aria-selected={current()}
              aria-level={row().depth + 1}
              tabIndex={Math.min(focused(), rows().length - 1) === index ? 0 : -1}
              ref={(element) => {
                buttons[index] = element;
              }}
              onFocus={() => setFocused(index)}
              onClick={() => choose(node())}
              onKeyDown={(event) => onKeyDown(event, index)}
            >
              <Show
                when={chapter()}
                keyed
                fallback={
                  <PathTreeRowLabel node={node()} expanded={open()}>
                    {node().name}
                  </PathTreeRowLabel>
                }
              >
                {(group) => (
                  <>
                    <span
                      class="tb-tree-twisty ui-icon"
                      aria-hidden="true"
                      onClick={(event) => {
                        event.stopPropagation();
                        activate(node());
                      }}
                    >
                      <Show when={open()} fallback={<ChevronRight />}>
                        <ChevronDown />
                      </Show>
                    </span>
                    <span class="review-chapter-number">
                      {group().number > 0 ? group().number : ""}
                    </span>
                    <span class="tb-row-leaf file-tree-name">{group().title}</span>
                    <span class="review-chapter-count">
                      {chapterReviewed(group())}/{group().files.length}
                    </span>
                  </>
                )}
              </Show>
              <DiffStats added={totals(node()).added} removed={totals(node()).removed} />
              <ReviewedMark reviewed={reviewed()} />
            </button>
          );
        }}
      </Index>
    </div>
  );
}
