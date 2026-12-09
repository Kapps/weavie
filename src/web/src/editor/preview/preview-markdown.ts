import { markdownHeadings } from "./markdown-blocks";
import { createMarkdownEngine } from "./markdown-renderer";

export const previewEngine = createMarkdownEngine({
  html: "any",
  images: "direct",
  allowMermaid: true,
  math: true,
  safeLinksOnly: false,
});

/** The one-based source line of a preview heading in the current Markdown working copy. */
export function headingLine(content: string, fragment: string): number | undefined {
  for (const { token, slug } of markdownHeadings(previewEngine.markdown.parse(content, {}))) {
    if (slug === fragment && token.map !== null) return token.map[0] + 1;
  }
  return undefined;
}
