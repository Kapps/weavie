// Maths parsed as VS Code's Markdown preview parses it: `$…$`, $`…`$, `$$…$$` and ```math fences. The parser
// leaves a placeholder holding the TeX, which hydrateMath renders after the sanitizer has passed it. Only KaTeX
// is a lazy load, started by the first placeholder.

import katexParser from "@vscode/markdown-it-katex";
import DOMPurify from "dompurify";
import type MarkdownIt from "markdown-it";

// A per-load class: a document's own raw HTML can't guess it to pose as a formula.
export const FORMULA = `math-${crypto.randomUUID().slice(0, 8)}`;
const DISPLAY = "math-display";
const RENDERED = "math-rendered";
const PENDING = `.${FORMULA}:not(.${RENDERED})`;

type Katex = typeof import("katex").default;
type Parser = typeof katexParser;
// A bundler hands over the CommonJS parser as its exports object, Node as the function itself.
const parser = katexParser as Parser | { default: Parser };

export function math(markdown: MarkdownIt): void {
  // The parser renders through the KaTeX it is given, and calls nothing but renderToString.
  const placeholders: Pick<Katex, "renderToString"> = {
    renderToString: (tex, options) =>
      `<span class="${FORMULA}${options?.displayMode ? ` ${DISPLAY}` : ""}">${markdown.utils.escapeHtml(tex)}</span>`,
  };
  markdown.use("default" in parser ? parser.default : parser, {
    enableFencedBlocks: true,
    katex: placeholders as Katex,
  });
}

let katex: Katex | undefined;
let loading: Promise<Katex> | undefined;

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

// KaTeX's output is sanitized like the rest of the document; the formula keeps its TeX for unrenderMath.
function render(loaded: Katex, root: ParentNode): void {
  for (const node of root.querySelectorAll<HTMLElement>(PENDING)) {
    node.dataset.source = node.textContent ?? "";
    node.innerHTML = DOMPurify.sanitize(
      texHtml(loaded, node.dataset.source, node.classList.contains(DISPLAY)),
    );
    node.classList.add(RENDERED);
  }
}

/** Puts each rendered formula under `root` back to its TeX, so its text reads as its source does. */
export function unrenderMath(root: ParentNode): void {
  for (const node of root.querySelectorAll<HTMLElement>(`.${FORMULA}.${RENDERED}`))
    node.textContent = node.dataset.source ?? "";
}

/** KaTeX's markup for untrusted `tex`: `trust` stays off, and no length passes 50em to cover the text around it. */
export const texHtml = (loaded: Katex, tex: string, display: boolean): string =>
  loaded.renderToString(tex, { displayMode: display, throwOnError: false, maxSize: 50 });
