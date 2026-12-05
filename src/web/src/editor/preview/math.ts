// Maths parsed as VS Code's Markdown preview parses it: `$…$`, $`…`$, `$$…$$` and ```math fences. The parser
// leaves a placeholder holding the TeX, which hydrateMath renders after the sanitizer has passed it. The parser
// and KaTeX are one lazy load, started by the first document that could hold maths.

import DOMPurify from "dompurify";
import type MarkdownIt from "markdown-it";

// A per-load class: a document's own raw HTML can't guess it to pose as a formula.
export const FORMULA = `math-${crypto.randomUUID().slice(0, 8)}`;
const DISPLAY = "math-display";
const RENDERED = "math-rendered";

type Katex = typeof import("katex").default;
interface Loaded {
  katex: Katex;
  plugin: typeof import("@vscode/markdown-it-katex").default;
}
let loaded: Loaded | undefined;
let loading: Promise<void> | undefined;
const engines: MarkdownIt[] = [];
const waiting = new Set<() => void>();

/** Has `markdown` parse maths from the moment the parser has loaded. */
export function math(markdown: MarkdownIt): void {
  engines.push(markdown);
  if (loaded !== undefined) install(markdown, loaded);
}

function install(markdown: MarkdownIt, { katex, plugin }: Loaded): void {
  const renderToString: Katex["renderToString"] = (tex, options) =>
    `<span class="${FORMULA}${options?.displayMode ? ` ${DISPLAY}` : ""}">${markdown.utils.escapeHtml(tex)}</span>`;
  markdown.use(plugin, { enableFencedBlocks: true, katex: { ...katex, renderToString } });
}

export function loadMath(): Promise<void> {
  loading ??= Promise.all([
    import("@vscode/markdown-it-katex"),
    import("katex"),
    import("katex/dist/katex.min.css"),
  ]).then(([module, katex]) => {
    // A bundler hands over the CommonJS plugin as its exports object, Node as the function itself.
    const plugin = module.default as Loaded["plugin"] | { default: Loaded["plugin"] };
    loaded = { katex: katex.default, plugin: "default" in plugin ? plugin.default : plugin };
    for (const markdown of engines) install(markdown, loaded);
    for (const ready of waiting) ready();
    waiting.clear();
  });
  return loading;
}

/** Whether maths is parsed now; what a document rendered before that holds is stale. */
export const mathLoaded = (): boolean => loaded !== undefined;

/** Whether `text` could hold maths: a dollar, or "math" after a fence marker. Sure of a no, not of a yes. */
export const mayHoldMath = (text: string): boolean => /\$|[`~]{3}[ \t]*math/i.test(text);

/** Starts loading the parser when `text` could hold maths. */
export function wantMath(text: string): void {
  if (loaded === undefined && mayHoldMath(text)) void loadMath();
}

/** Runs `ready` once when the parser loads after now, to render again; returns the unsubscribe. */
export function onMathReady(ready: () => void): () => void {
  if (loaded === undefined) waiting.add(ready);
  return () => waiting.delete(ready);
}

/** Renders the maths placeholders under `root`. */
export function hydrateMath(root: ParentNode): void {
  if (loaded === undefined) return;
  for (const node of root.querySelectorAll<HTMLElement>(`.${FORMULA}:not(.${RENDERED})`)) {
    node.dataset.source = node.textContent ?? "";
    // KaTeX's output is sanitized like the rest of the document.
    node.innerHTML = DOMPurify.sanitize(
      texHtml(loaded.katex, node.dataset.source, node.classList.contains(DISPLAY)),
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
export const texHtml = (katex: Katex, tex: string, display: boolean): string =>
  katex.renderToString(tex, { displayMode: display, throwOnError: false, maxSize: 50 });
