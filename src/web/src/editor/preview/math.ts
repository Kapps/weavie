// Maths as GitHub writes it: `$…$` inline, `$$…$$` and ```math fences on display. The parser leaves a
// `.math` placeholder holding the TeX; hydrateMath renders it once KaTeX, a lazy chunk, has loaded.

import DOMPurify from "dompurify";
import type MarkdownIt from "markdown-it";
import type StateBlock from "markdown-it/lib/rules_block/state_block.mjs";
import type StateInline from "markdown-it/lib/rules_inline/state_inline.mjs";
import type Token from "markdown-it/lib/token.mjs";

const DISPLAY = "math-display";
const RENDERED = "math-rendered";

export function math(markdown: MarkdownIt): void {
  const placeholder = (token: Token | undefined, display: boolean): string =>
    `<span class="math${display ? ` ${DISPLAY}` : ""}">${markdown.utils.escapeHtml(token?.content ?? "")}</span>`;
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

// The first unescaped `marker` at or after `from`, or -1.
function closing(source: string, from: number, marker: string): number {
  for (let at = from; at < source.length; at += 1) {
    if (source[at] === "\\") at += 1;
    else if (source.startsWith(marker, at)) return at;
  }
  return -1;
}

// Pandoc's rule, which GitHub follows: an opening `$` has text right after it, a closing `$` has text right
// before it and no digit after, so "$5 and $10" stays prose.
function inlineMath(state: StateInline, silent: boolean): boolean {
  const { src, pos } = state;
  if (src[pos] !== "$") return false;
  const marker = src[pos + 1] === "$" ? "$$" : "$";
  const start = pos + marker.length;
  const end = closing(src, start, marker);
  const content = src.slice(start, end);
  if (end === -1 || content.trim() === "") return false;
  if (marker === "$" && (/^\s|\s$/.test(content) || /\d/.test(src[end + 1] ?? ""))) return false;
  if (!silent) {
    const token = state.push("math_inline", "", 0);
    token.markup = marker;
    token.content = content.trim();
  }
  state.pos = end + marker.length;
  return true;
}

// `$$` opening a line, up to the `$$` that ends a line; a blank line in between leaves it as prose.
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
  let line = startLine;
  let body = text(line).slice(2).trimEnd();
  while (!body.endsWith("$$")) {
    line += 1;
    if (line >= endLine || state.isEmpty(line) || (state.sCount[line] ?? 0) < state.blkIndent)
      return false;
    body += `\n${text(line).trimEnd()}`;
  }
  const content = body.slice(0, -2).trim();
  if (content === "") return false;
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

/** Renders the maths placeholders under `root`: at once when KaTeX is loaded, else when it arrives. */
export function hydrateMath(root: ParentNode): void {
  const pending = [...root.querySelectorAll<HTMLElement>(`.math:not(.${RENDERED})`)];
  if (pending.length === 0) return;
  if (katex !== undefined) {
    render(katex, pending);
    return;
  }
  loading ??= Promise.all([import("katex"), import("katex/dist/katex.min.css")]).then(
    ([module]) => {
      katex = module.default;
      return katex;
    },
  );
  void loading.then((loaded) => render(loaded, pending));
}

// The TeX is untrusted document text: KaTeX runs untrusted (its default), and its output is sanitized like the
// rest of the document. A formula KaTeX can't parse renders as its source in the error colour.
function render(loaded: Katex, pending: HTMLElement[]): void {
  for (const node of pending) {
    node.innerHTML = DOMPurify.sanitize(
      loaded.renderToString(node.textContent ?? "", {
        displayMode: node.classList.contains(DISPLAY),
        throwOnError: false,
      }),
    );
    node.classList.add(RENDERED);
  }
}
