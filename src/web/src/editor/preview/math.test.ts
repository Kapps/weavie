import katex from "katex";
import MarkdownIt from "markdown-it";
import { beforeAll, describe, expect, it } from "vitest";
import { markdownBlocks } from "./markdown-blocks";
import { FORMULA, loadMath, math, texHtml } from "./math";

const markdown = new MarkdownIt({ html: true, typographer: true });
math(markdown);
const render = (content: string): string => markdown.render(content).trim();
const inline = (tex: string): string => `<span class="${FORMULA}">${tex}</span>`;
const display = (tex: string): string =>
  `<p class="katex-block"><span class="${FORMULA} math-display">${tex}</span></p>`;

describe("maths", () => {
  it("is prose until the parser has loaded", () => {
    expect(render("$x$")).toBe("<p>$x$</p>");
  });

  describe("once loaded", () => {
    beforeAll(loadMath);

    it.each([
      ["A $\\color{red}{\\bigstar}$ star", `<p>A ${inline("\\color{red}{\\bigstar}")} star</p>`],
      ["A $`a_1 * b_2`$ star", `<p>A ${inline("a_1 * b_2")} star</p>`],
      ["$a < b$", `<p>${inline("a &lt; b")}</p>`],
      ["$$\nx^2\n+ y\n$$", display("x^2\n+ y\n")],
      ["```math\nx^2\n```", display("x^2\n")],
      ["$5 and $10", "<p>$5 and $10</p>"],
      ["`$x$`", "<p><code>$x$</code></p>"],
      ['<span class="math"><b>total</b></span>', '<p><span class="math"><b>total</b></span></p>'],
      // The parser pairs a `$` in prose with one inside a code span or an HTML tag.
      ["Pay [$5](price) or use `US$`.", `<p>Pay [${inline("5](price) or use `US")}\`.</p>`],
      ['$5 <b title="x$">bold</b>', `<p>${inline("5 &lt;b title=&quot;x")}&quot;&gt;bold</b></p>`],
    ])("renders %j", (content, html) => {
      expect(render(content)).toBe(html);
    });

    it("keeps a display block as one structural block with its lines", () => {
      expect(markdownBlocks(markdown, "one\n\n$$\nx\n$$\n\ntwo\n")[1]).toMatchObject({
        start: 2,
        end: 5,
        code: true,
      });
    });
  });
});

it("renders untrusted TeX with no link and no length past the bound", () => {
  expect(texHtml(katex, "\\href{javascript:alert(1)}{x}", false)).not.toContain("href=");
  expect(texHtml(katex, "\\rule{500em}{500em}", true)).toContain("border-top-width:50em");
});
