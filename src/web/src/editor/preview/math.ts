// Maths as GitHub writes it: `$…$` and $`…`$ inline, `$$…$$` and ```math fences on display. The parser leaves a
// placeholder holding the TeX; hydrateMath renders it once KaTeX, a lazy chunk, has loaded.

import DOMPurify from "dompurify";
import type MarkdownIt from "markdown-it";
import { HTML_TAG_RE } from "markdown-it/lib/common/html_re.mjs";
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
    for (const token of state.tokens)
      if (token.type === "fence" && token.info.trim() === "math") token.type = "math_block";
  });
  markdown.renderer.rules.math_inline = (tokens, index) =>
    placeholder(tokens[index], tokens[index]?.markup === "$$");
  markdown.renderer.rules.math_block = (tokens, index) =>
    `<p>${placeholder(tokens[index], true)}</p>\n`;
}

// The first unescaped `marker` in `[from, to)`, or -1. In prose a formula never reaches into a code span, an
// HTML tag, or past the `]` that ends a link's text.
function closing(source: string, from: number, to: number, marker: string, prose: boolean): number {
  let brackets = 0;
  for (let at = from; at < to; at += 1) {
    const char = source[at];
    if (char === "\\") at += 1;
    else if (source.startsWith(marker, at)) return at;
    else if (!prose) continue;
    else if (char === "`" || (char === "<" && HTML_TAG_RE.test(source.slice(at, to)))) return -1;
    else if (char === "[") brackets += 1;
    else if (char === "]" && --brackets < 0 && /[([]/.test(source[at + 1] ?? "")) return -1;
  }
  return -1;
}

// As GitHub reads it: an opening `$` has text right after it, a closing `$` has text right before it and no
// letter or digit after, so "$5 and $10" and "$HOME/$PATH" stay prose. Between $` and `$ the TeX is literal,
// with no such rule; without its closing `$ that form is a dollar and a code span.
function inlineMath(state: StateInline, silent: boolean): boolean {
  const { src, pos, posMax } = state;
  if (src[pos] !== "$") return false;
  const literal = src.startsWith("$`", pos) ? src.indexOf("`$", pos + 2) : -1;
  const quoted = literal !== -1 && literal + 2 <= posMax;
  const open = quoted ? "$`" : src[pos + 1] === "$" ? "$$" : "$";
  const start = pos + open.length;
  const end = quoted ? literal : closing(src, start, posMax, open, true);
  const content = src.slice(start, end);
  if (end === -1 || content.trim() === "") return false;
  if (open === "$" && (/^\s|\s$/.test(content) || /\w/.test(src[end + 1] ?? ""))) return false;
  if (!silent) {
    const token = state.push("math_inline", "", 0);
    token.markup = open;
    token.content = content.trim();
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
  const lines: string[] = [];
  let last = text(startLine).slice(2);
  let end = closing(last, 0, last.length, "$$", false);
  for (let line = startLine + 1; end === -1; line += 1) {
    if (line >= endLine || state.isEmpty(line) || (state.sCount[line] ?? 0) < state.blkIndent)
      return false;
    lines.push(last);
    last = text(line);
    end = closing(last, 0, last.length, "$$", false);
  }
  const content = [...lines, last.slice(0, end)].join("\n").trim();
  if (content === "" || last.slice(end + 2).trim() !== "") return false;
  if (!silent) {
    const token = state.push("math_block", "", 0);
    token.block = true;
    token.content = content;
    token.map = [startLine, startLine + lines.length + 1];
    state.line = startLine + lines.length + 1;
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

/** Puts each rendered formula under `root` back to its TeX, so its text reads as its source does. */
export function unrenderMath(root: ParentNode): void {
  for (const node of root.querySelectorAll(`.${FORMULA}.${RENDERED}`))
    node.textContent = node.querySelector("annotation")?.textContent ?? "";
}

/** KaTeX's markup for untrusted `tex`: `trust` stays off, and no length passes 50em to cover the text around it. */
export const texHtml = (loaded: Katex, tex: string, display: boolean): string =>
  loaded.renderToString(tex, { displayMode: display, throwOnError: false, maxSize: 50 });

// KaTeX's output is sanitized like the rest of the document.
function render(loaded: Katex, root: ParentNode): void {
  for (const node of root.querySelectorAll<HTMLElement>(PENDING)) {
    node.innerHTML = DOMPurify.sanitize(
      texHtml(loaded, node.textContent ?? "", node.classList.contains(DISPLAY)),
    );
    node.classList.add(RENDERED);
  }
}
