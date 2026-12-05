// Maths as GitHub writes it: `$…$` and $`…`$ inline, `$$…$$` and ```math fences on display. The parser leaves a
// placeholder holding the formula as written; hydrateMath renders it once KaTeX, a lazy chunk, has loaded.

import DOMPurify from "dompurify";
import type MarkdownIt from "markdown-it";
import type StateBlock from "markdown-it/lib/rules_block/state_block.mjs";
import type StateInline from "markdown-it/lib/rules_inline/state_inline.mjs";
import type Token from "markdown-it/lib/token.mjs";

// A per-load class: a document's own raw HTML can't guess it to pose as a formula.
export const FORMULA = `math-${crypto.randomUUID().slice(0, 8)}`;
const DISPLAY = "math-display";
const RENDERED = "math-rendered";

export function math(markdown: MarkdownIt): void {
  const placeholder = (token: Token | undefined, display: boolean): string =>
    `<span class="${FORMULA}${display ? ` ${DISPLAY}` : ""}">${markdown.utils.escapeHtml(token?.content ?? "")}</span>`;
  markdown.inline.ruler.after("escape", "math_inline", inlineMath);
  markdown.block.ruler.after("blockquote", "math_block", blockMath, {
    alt: ["paragraph", "reference", "blockquote", "list"],
  });
  markdown.core.ruler.after("block", "math_fence", (state) => {
    for (const token of state.tokens) {
      if (token.type !== "fence" || token.info.trim() !== "math") continue;
      token.type = "math_block";
      token.content = `$$\n${token.content}$$`;
    }
  });
  markdown.renderer.rules.math_inline = (tokens, index) =>
    placeholder(tokens[index], tokens[index]?.markup === "$$");
  markdown.renderer.rules.math_block = (tokens, index) =>
    `<p>${placeholder(tokens[index], true)}</p>\n`;
}

/** The TeX of a formula as written: its source without the delimiters. */
export function texOf(source: string): string {
  const delimiter = /^\$[$`]/.test(source) ? 2 : 1;
  return source.slice(delimiter, -delimiter).trim();
}

// Where a formula opened in prose closes, or -1. markdown-it steps over every other inline construct whole, so
// a `$` inside a code span, an HTML tag or a link never closes it.
function closing(state: StateInline, from: number, marker: string): number {
  const { pos, src } = state;
  const last = state.posMax - marker.length;
  state.pos = from;
  while (state.pos <= last && !src.startsWith(marker, state.pos)) state.md.inline.skipToken(state);
  const end = state.pos <= last ? state.pos : -1;
  state.pos = pos;
  return end;
}

// The next "`$" of each parse, so a run of unclosed $` openers searches the text once.
const quoteEnds = new WeakMap<StateInline, number>();

function quoteEnd(state: StateInline, from: number): number {
  let at = quoteEnds.get(state);
  if (at === undefined || (at !== -1 && at < from)) {
    at = state.src.indexOf("`$", from);
    quoteEnds.set(state, at);
  }
  return at + 2 <= state.posMax ? at : -1;
}

// As GitHub reads it: an opening `$` has text right after it, a closing `$` has text right before it and no
// letter or digit after, so "$5 and $10" and "$HOME/$PATH" stay prose. Between $` and `$ the TeX is literal,
// with no such rule; without its closing `$ that form is a dollar and a code span.
function inlineMath(state: StateInline, silent: boolean): boolean {
  const { src, pos } = state;
  if (src[pos] !== "$") return false;
  const quoted = src[pos + 1] === "`" ? quoteEnd(state, pos + 2) : -1;
  const open = quoted !== -1 ? "$`" : src[pos + 1] === "$" ? "$$" : "$";
  const start = pos + open.length;
  if (open === "$" && /[\s`]/.test(src[start] ?? " ")) return false;
  const end = quoted !== -1 ? quoted : closing(state, start, open);
  if (end === -1 || src.slice(start, end).trim() === "") return false;
  if (open === "$" && (/\s/.test(src[end - 1] ?? "") || /[\p{L}\p{N}]/u.test(src[end + 1] ?? "")))
    return false;
  if (!silent) {
    const token = state.push("math_inline", "", 0);
    token.markup = open;
    token.content = src.slice(pos, end + open.length);
  }
  state.pos = end + open.length;
  return true;
}

// `$$` opening a line, up to a `$$` that ends a line; a blank line or text after that `$$` leaves it as prose.
function blockMath(
  state: StateBlock,
  startLine: number,
  endLine: number,
  silent: boolean,
): boolean {
  const text = (line: number): string =>
    state.src.slice((state.bMarks[line] ?? 0) + (state.tShift[line] ?? 0), state.eMarks[line]);
  if ((state.sCount[startLine] ?? 0) - state.blkIndent >= 4 || !text(startLine).startsWith("$$"))
    return false;
  const close = /(?<!\\)\$\$/;
  const lines: string[] = [];
  let last = text(startLine).slice(2);
  let line = startLine;
  while (!close.test(last)) {
    line += 1;
    if (line >= endLine || state.isEmpty(line) || (state.sCount[line] ?? 0) < state.blkIndent)
      return false;
    lines.push(last);
    last = text(line);
  }
  const end = last.search(close);
  const content = `$$${[...lines, last.slice(0, end)].join("\n")}$$`;
  if (texOf(content) === "" || last.slice(end + 2).trim() !== "") return false;
  if (!silent) {
    const token = state.push("math_block", "", 0);
    token.block = true;
    token.content = content;
    token.map = [startLine, line + 1];
    state.line = line + 1;
  }
  return true;
}

type Katex = typeof import("katex").default;
let katex: Katex | undefined;
let loading: Promise<Katex> | undefined;
const PENDING = `.${FORMULA}:not(.${RENDERED})`;

/** Renders the maths placeholders under `root`: at once when KaTeX is loaded, else when it arrives. */
export function hydrateMath(root: ParentNode): void {
  if (root.querySelector(PENDING) === null) return;
  if (katex !== undefined) {
    render(katex, root);
    return;
  }
  loading ??= Promise.all([import("katex"), import("katex/dist/katex.min.css")]).then(
    ([module]) => {
      katex = module.default;
      return katex;
    },
  );
  void loading.then((loaded) => render(loaded, root));
}

/** Puts each rendered formula under `root` back as it was written, so its text reads as its source does. */
export function unrenderMath(root: ParentNode): void {
  for (const node of root.querySelectorAll<HTMLElement>(`.${FORMULA}.${RENDERED}`))
    node.textContent = node.dataset.source ?? "";
}

/** KaTeX's markup for untrusted `tex`: `trust` stays off, and no length passes 50em to cover the text around it. */
export const texHtml = (loaded: Katex, tex: string, display: boolean): string =>
  loaded.renderToString(tex, { displayMode: display, throwOnError: false, maxSize: 50 });

// KaTeX's output is sanitized like the rest of the document; the formula keeps its source for unrenderMath.
function render(loaded: Katex, root: ParentNode): void {
  for (const node of root.querySelectorAll<HTMLElement>(PENDING)) {
    node.dataset.source = node.textContent ?? "";
    node.innerHTML = DOMPurify.sanitize(
      texHtml(loaded, texOf(node.dataset.source), node.classList.contains(DISPLAY)),
    );
    node.classList.add(RENDERED);
  }
}
