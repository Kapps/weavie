import katex from "katex";
import MarkdownIt from "markdown-it";
import { describe, expect, it } from "vitest";
import { markdownBlocks } from "./markdown-blocks";
import { FORMULA, math, texHtml } from "./math";

const markdown = new MarkdownIt({ html: true, typographer: true }).use(math);
const render = (content: string): string => markdown.render(content).trim();
const inline = (tex: string): string => `<span class="${FORMULA}">${tex}</span>`;
const display = (tex: string): string => `<span class="${FORMULA} math-display">${tex}</span>`;

describe("maths delimiters", () => {
  it.each([
    ["A $\\color{red}{\\bigstar}$ star", `A ${inline("\\color{red}{\\bigstar}")} star`],
    ["$a_1 * b_2 * c$", inline("a_1 * b_2 * c")],
    ["$a < b$ and $[0, 1)$", `${inline("a &lt; b")} and ${inline("[0, 1)")}`],
    ["$5 and $x$", `$5 and ${inline("x")}`],
    ["A $`\\color{red}{\\bigstar}`$ star", `A ${inline("\\color{red}{\\bigstar}")} star`],
    ["$`a_1 * b_2 * c`$", inline("a_1 * b_2 * c")],
    ["$`a \\$ b`$x and $`5`$10", `${inline("a \\$ b")}x and ${inline("5")}10`],
    ["$$x^2$$", display("x^2")],
    ["$$\nx^2\n+ y\n$$", display("x^2\n+ y")],
    ["so $$x^2$$ holds", `so ${display("x^2")} holds`],
    ["$$a$$ and $$b$$", `${display("a")} and ${display("b")}`],
    ["```math\nx^2\n```", display("x^2\n")],
  ])("renders %j", (content, html) => {
    expect(render(content)).toBe(`<p>${html}</p>`);
  });

  it.each([
    "$5 and $10",
    "between $5 and $10, or $20",
    "costs $5-$10",
    "$HOME and $PATH",
    "$HOME/$PATH",
    "5$ to 10$",
    "\\$x\\$",
    "$ x$",
    "$$",
    "$``$",
    "$$\nx^2\n\nmore",
    '<span class="math"><b>total cost</b></span>',
  ])("leaves %j as prose", (content) => {
    expect(render(content)).not.toContain(FORMULA);
  });

  // A formula opened in prose never closes inside, or reaches across, another construct.
  it.each([
    ["`$x$`", "<code>$x$</code>"],
    ["costs $`5` and $`6`", "costs $<code>5</code> and $<code>6</code>"],
    ["Pay [$5](price) or use `US$`.", 'Pay <a href="price">$5</a> or use <code>US$</code>.'],
    ['$5 <b title="x$">bold</b>', '$5 <b title="x$">bold</b>'],
    ["[$x$ and $y$](u)", `<a href="u">${inline("x")} and ${inline("y")}</a>`],
    ["*$5* and *$6*", "<em>$5</em> and <em>$6</em>"],
  ])("keeps the tokens of %j", (content, html) => {
    expect(render(content)).toBe(`<p>${html}</p>`);
  });

  it("keeps a display block as one structural block with its lines", () => {
    expect(markdownBlocks(markdown, "one\n\n$$\nx\n$$\n\ntwo\n")[1]).toMatchObject({
      start: 2,
      end: 5,
      code: true,
    });
  });

  it("parses a long display block in linear time", () => {
    const lines = Array.from({ length: 40_000 }, (_, index) => `x_${index} +`).join("\n");
    const started = performance.now();
    expect(render(`$$\n${lines}\n1\n$$`)).toContain(FORMULA);
    expect(performance.now() - started).toBeLessThan(2000);
  });
});

describe("KaTeX output", () => {
  it("renders the red star as coloured maths", () => {
    const html = texHtml(katex, "\\color{red}{\\bigstar}", false);
    expect(html).toContain("color:red");
    expect(html).toContain("★");
  });

  it("refuses a link and bounds a length", () => {
    expect(texHtml(katex, "\\href{javascript:alert(1)}{x}", false)).not.toContain("href=");
    expect(texHtml(katex, "\\rule{500em}{500em}", true)).toContain("border-top-width:50em");
  });
});
