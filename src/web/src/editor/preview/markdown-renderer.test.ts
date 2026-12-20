import MarkdownIt from "markdown-it";
import { describe, expect, it } from "vitest";
import { isWebContentLink, parseFileReference } from "../../content-links";
import {
  createMarkdownEngine,
  isSafeAgentLink,
  type MarkdownProfile,
  taskLists,
} from "./markdown-renderer";

describe("agent Markdown link policy", () => {
  it("allows web and workspace targets", () => {
    expect(isSafeAgentLink("https://example.com/path")).toBe(true);
    expect(isSafeAgentLink("src/app.ts:12")).toBe(true);
    expect(isSafeAgentLink("C:\\repo\\app.cs:7")).toBe(true);
  });

  it.each([
    ["/tmp/my notes.html:1", "/tmp/my notes.html", 1],
    ["~/docs/notes.html:8", "~/docs/notes.html", 8],
    ["C:/my docs/notes.html:2", "C:/my docs/notes.html", 2],
    ["C:/docs/notes%3A12:34:5", "C:/docs/notes:12", 34],
    ["notes.html:3", "./notes.html", 3],
    ["run%3A12", "run:12", undefined],
    ["//server/share/app.ts:7", "//server/share/app.ts", 7],
  ] as const)("keeps the authored path and line for %s", (target, file, line) => {
    const { markdown } = createMarkdownEngine({
      html: "none",
      images: "hosted",
      allowMermaid: false,
      math: false,
      safeLinksOnly: true,
    });
    const href = /href="([^"]+)"/.exec(markdown.renderInline(`[notes](<${target}>)`))![1]!;
    expect(isWebContentLink(href)).toBe(false);
    const reference = parseFileReference(href);
    expect(decodeURIComponent(reference.path)).toBe(file);
    expect(reference.line).toBe(line);
  });

  it("rejects executable, embedded-data, and direct file schemes", () => {
    expect(isSafeAgentLink("javascript:alert(1)")).toBe(false);
    expect(isSafeAgentLink("data:text/html,hello")).toBe(false);
    expect(isSafeAgentLink("file:///etc/passwd")).toBe(false);
    expect(isSafeAgentLink("vscode://file/repo/app.ts")).toBe(false);
  });
});

describe("task lists", () => {
  const render = (content: string): string => new MarkdownIt().use(taskLists).render(content);

  it("renders GFM markers as disabled checkboxes on the item and marks the list", () => {
    expect(render("- [ ] open\n- [x] done\n- plain")).toBe(
      '<ul class="contains-task-list">\n' +
        '<li class="task-list-item"><input type="checkbox" class="task-list-item-checkbox" disabled> open</li>\n' +
        '<li class="task-list-item"><input type="checkbox" class="task-list-item-checkbox" disabled checked> done</li>\n' +
        "<li>plain</li>\n</ul>\n",
    );
  });

  it("marks the enclosing list of a nested or ordered item", () => {
    expect(render("- parent\n  1. [X] child")).toContain(
      '<ol class="contains-task-list">\n<li class="task-list-item"><input',
    );
  });

  it("leaves brackets that are not a leading marker alone", () => {
    expect(render("- [link]\n- a [ ] b\n\n[ ] not a list")).not.toContain("<input");
  });
});

describe("image modes", () => {
  const render = (images: MarkdownProfile["images"], content: string): string =>
    createMarkdownEngine({
      html: "none",
      images,
      allowMermaid: false,
      math: true,
      safeLinksOnly: true,
    }).markdown.render(content);

  it("leaves a hosted image as an inert placeholder naming its source", () => {
    const html = render("hosted", '![a "shot"](<shots/one two.png>)');
    expect(html).toContain(
      '<span class="agent-image" data-src="shots/one%20two.png" data-alt="a &quot;shot&quot;"></span>',
    );
    expect(html).not.toContain("<img");
  });

  it("drops a hosted image whose target the link policy refuses", () => {
    expect(render("hosted", "![x](javascript:alert(1))")).not.toContain("agent-image");
  });

  it("renders the escaped description in alt-text mode", () => {
    expect(render("alt", "![**A** & B](shot.png)")).toBe("<p>A &amp; B</p>\n");
  });

  it("renders a direct image as an img", () => {
    expect(render("direct", "![shot](https://example.com/a.png)")).toContain(
      '<img src="https://example.com/a.png" alt="shot">',
    );
  });
});
