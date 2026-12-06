import { createMarkdownEngine } from "./markdown-renderer";

export const previewEngine = createMarkdownEngine({
  html: "any",
  images: "direct",
  allowMermaid: true,
  math: true,
  safeLinksOnly: false,
});
