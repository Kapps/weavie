import DOMPurify from "dompurify";

// Mermaid is hundreds of KB, so it's imported lazily — only a preview that actually contains a `mermaid`
// fence ever downloads it. The promise is memoized so the import + initialize happens once per session.
type Mermaid = typeof import("mermaid").default;
let mermaidPromise: Promise<Mermaid> | undefined;

function loadMermaid(): Promise<Mermaid> {
  if (mermaidPromise === undefined) {
    mermaidPromise = import("mermaid").then((mod) => mod.default);
  }
  return mermaidPromise;
}

let renderCount = 0;

/** Maps the active Weavie palette (live CSS vars) onto Mermaid's `base` theme so diagrams track the theme. */
function themeConfig(): Parameters<Mermaid["initialize"]>[0] {
  const css = getComputedStyle(document.documentElement);
  const v = (name: string): string => css.getPropertyValue(name).trim();
  return {
    startOnLoad: false,
    securityLevel: "strict",
    suppressErrorRendering: true,
    // SVG-native <text> labels, not HTML-in-<foreignObject> — the SVG-profile sanitize below strips
    // foreignObject, which silently deleted every node label.
    htmlLabels: false,
    flowchart: { htmlLabels: false },
    theme: "base",
    themeVariables: {
      darkMode: document.documentElement.dataset.themeType === "dark",
      background: v("--bg"),
      primaryColor: v("--bar"),
      primaryTextColor: v("--fg"),
      primaryBorderColor: v("--border"),
      secondaryColor: v("--bar"),
      tertiaryColor: v("--bg"),
      lineColor: v("--accent"),
      textColor: v("--fg"),
      fontFamily: "inherit",
    },
  };
}

export interface MermaidHydration {
  element: HTMLElement;
  source: string;
  status: "rendered" | "syntax-error" | "render-error";
}

function sourceBlock(
  element: HTMLElement,
  source: string,
  status: "syntax-error" | "render-error",
): MermaidHydration {
  element.className = "mermaid-source";
  element.dataset.mermaidError =
    status === "syntax-error"
      ? "Mermaid preview unavailable: syntax error."
      : "Mermaid preview unavailable: rendering failed.";
  return { element, source, status };
}

/**
 * Fills every `pre.mermaid-pending` placeholder under `root` with rendered, sanitized SVG. `isCurrent`
 * is re-checked after each await so a render resolving after a newer edit (or theme switch) is discarded
 * instead of landing in stale DOM. Invalid diagrams remain as source; Mermaid's own error rendering is
 * suppressed so it cannot leave its temporary error SVG attached to the document body.
 */
export async function hydrateMermaid(
  root: HTMLElement,
  isCurrent: () => boolean,
): Promise<MermaidHydration[]> {
  const pending = root.querySelectorAll<HTMLElement>("pre.mermaid-pending");
  if (pending.length === 0) {
    return [];
  }
  const hydrated: MermaidHydration[] = [];
  const mermaid = await loadMermaid();
  if (!isCurrent()) {
    return hydrated;
  }
  mermaid.initialize(themeConfig());
  for (const node of pending) {
    const source = node.textContent ?? "";
    const parsed = await mermaid.parse(source, { suppressErrors: true });
    if (!isCurrent()) {
      return hydrated;
    }
    if (parsed === false) {
      hydrated.push(sourceBlock(node, source, "syntax-error"));
      continue;
    }
    renderCount += 1;
    // mermaid.render names the output SVG with this id and cleans up the off-screen node it measured in,
    // so the id must not be reused to remove anything — doing so would delete the rendered SVG itself.
    const id = `weavie-mermaid-${renderCount}`;
    try {
      const diagram = await mermaid.render(id, source, undefined, isCurrent);
      if (diagram === undefined || !isCurrent()) {
        return hydrated;
      }
      const wrapper = document.createElement("div");
      wrapper.className = "mermaid-rendered";
      // Mermaid SVG is generated, but the diagram source is untrusted file content — keep it inside the
      // same DOMPurify boundary as the rest of the preview, via the SVG profile.
      wrapper.innerHTML = DOMPurify.sanitize(diagram.svg, {
        USE_PROFILES: { svg: true, svgFilters: true },
      });
      node.replaceWith(wrapper);
      hydrated.push({ element: wrapper, source, status: "rendered" });
    } catch {
      if (!isCurrent()) {
        return hydrated;
      }
      hydrated.push(sourceBlock(node, source, "render-error"));
    }
  }
  return hydrated;
}
