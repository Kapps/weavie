import katex from "katex";
import MarkdownIt from "markdown-it";
import { describe, expect, it } from "vitest";
import { markdownBlocks } from "./markdown-blocks";
import { math } from "./math";

const markdown = new MarkdownIt({ html: true, typographer: true }).use(math);
const render = (content: string): string => markdown.render(content).trim();
const inline = (tex: string): string => `<span class="math">${tex}</span>`;
const display = (tex: string): string => `<span class="math math-display">${tex}</span>`;

describe("maths delimiters", () => {
  it("leaves inline maths as a placeholder holding the TeX untouched by Markdown", () => {
    expect(render("A $\\color{red}{\\bigstar}$ star")).toBe(
      `<p>A ${inline("\\color{red}{\\bigstar}")} star</p>`,
    );
    expect(render("$a_1 * b_2 * c$")).toBe(`<p>${inline("a_1 * b_2 * c")}</p>`);
    expect(render("$a < b$")).toBe(`<p>${inline("a &lt; b")}</p>`);
  });

  it("keeps prices, shell variables and escaped dollars as prose", () => {
    for (const prose of [
      "$5 and $10",
      "between $5 and $10, or $20",
      "costs $5-$10",
      "$HOME and $PATH",
      "5$ to 10$",
      "\\$x\\$",
      "$ x$",
      "$$",
    ]) {
      expect(render(prose)).not.toContain("math");
    }
    expect(render("`$x$`")).toBe("<p><code>$x$</code></p>");
  });

  it("takes the maths that follows a price", () => {
    expect(render("$5 and $x$")).toBe(`<p>$5 and ${inline("x")}</p>`);
  });

  it("renders `$$` on display, on one line, across lines, or inside a paragraph", () => {
    expect(render("$$x^2$$")).toBe(`<p>${display("x^2")}</p>`);
    expect(render("$$\nx^2\n+ y\n$$")).toBe(`<p>${display("x^2\n+ y")}</p>`);
    expect(render("so $$x^2$$ holds")).toBe(`<p>so ${display("x^2")} holds</p>`);
    expect(render("```math\nx^2\n```")).toBe(`<p>${display("x^2\n")}</p>`);
  });

  it("leaves an unclosed `$$` as prose", () => {
    expect(render("$$\nx^2\n\nmore")).not.toContain("math");
  });

  it("keeps a display block as one structural block with its lines", () => {
    expect(markdownBlocks(markdown, "one\n\n$$\nx\n$$\n\ntwo\n")[1]).toMatchObject({
      start: 2,
      end: 5,
      code: true,
    });
  });
});

describe("KaTeX output", () => {
  it("renders the red star as coloured maths", () => {
    const html = katex.renderToString("\\color{red}{\\bigstar}", { throwOnError: false });
    expect(html).toContain("color:red");
    expect(html).toContain("★");
  });

  it("refuses commands that would reach outside the formula", () => {
    const html = katex.renderToString("\\href{javascript:alert(1)}{x}", { throwOnError: false });
    expect(html).not.toContain("href=");
  });
});
