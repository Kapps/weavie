// Pure line arithmetic behind in-place preview editing; block-editor.ts owns the DOM and the working copy.

import { mapLine } from "../line-anchor";
import { computeDiffLines } from "../review/diff-computation";

/** The open block's new line. Repeated text must still map from its original occurrence. */
export function relocate(
  before: string[],
  after: string[],
  text: string[],
  start: number,
): number | undefined {
  const matches = (lines: string[], at: number) =>
    text.every((part, index) => lines[at + index] === part);
  const next = after.findIndex((_, line) => matches(after, line));
  if (next === -1) return undefined;
  if (
    !before.some((_, line) => line !== start && matches(before, line)) &&
    !after.some((_, line) => line !== next && matches(after, line))
  )
    return next;

  const moved = mapSpan(before, after, start, text.length);
  if (moved === undefined || !matches(after, moved)) return undefined;
  // Identical neighbors can make a deletion align to either copy. Both directions must agree.
  const fromEnd = mapSpan(
    before.toReversed(),
    after.toReversed(),
    before.length - start - text.length,
    text.length,
  );
  return fromEnd === after.length - moved - text.length ? moved : undefined;
}

function mapSpan(
  before: string[],
  after: string[],
  start: number,
  length: number,
): number | undefined {
  const changes = computeDiffLines(before, after);
  if (changes === null) return undefined;
  const first = mapLine(changes, start + 1);
  const last = mapLine(changes, start + length);
  return first.exact && last.exact && last.afterLine - first.afterLine === length - 1
    ? first.afterLine - 1
    : undefined;
}

/** The caret in `source` for a caret after `rendered`, skipping the markup that rendering removed. */
export function sourceOffset(source: string, rendered: string): number {
  let offset = source.match(LIST_MARKER)?.[0].length ?? source.match(/^#+\s+/)?.[0].length ?? 0;
  for (const char of rendered.trimStart()) {
    const next = source.indexOf(char, offset);
    if (next !== -1) offset = next + 1;
  }
  return offset;
}

const LIST_MARKER = /^[\s>]*(?:[-*+]|\d+[.)])\s+(?:\[[ xX]\]\s+)?/;

/** The marker a new item after `line` starts with: same bullet, next number, unchecked box. */
export function nextListMarker(line: string): string {
  const marker = LIST_MARKER.exec(line)?.[0] ?? "- ";
  return marker.replace(/\d+/, (number) => String(Number(number) + 1)).replace(/\[[xX]\]/, "[ ]");
}

/** Whether `text` holds nothing but a list marker. */
export const isBareMarker = (text: string): boolean =>
  text.trim() !== "" && text.replace(LIST_MARKER, "").trim() === "";

/** The blank lines to insert at `at` so a new block can sit on its own `line` after the block ending at `after`. */
export function gapInsertion(
  lines: string[],
  after: number,
): { at: number; insert: string[]; line: number } {
  if (lines.length === 1 && lines[0] === "") return { at: 0, insert: [], line: 0 };
  if (after >= lines.length) return { at: lines.length, insert: ["", ""], line: lines.length + 1 };
  if (lines[after]?.trim() !== "") return { at: after, insert: ["", "", ""], line: after + 1 };
  const atEnd = after + 1 === lines.length;
  return { at: after + 1, insert: atEnd ? [""] : ["", ""], line: after + 1 };
}
