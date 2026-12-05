# Editable Markdown preview

Markdown is how plans and specs get reviewed, so it opens rendered (`editor.markdownView`, default `preview`)
and stays editable there. Clicking a block shows its Markdown in place; the rest of the document stays rendered.
The Source/Preview toggle overrides the default per file.
A file with pending agent changes stays rendered and is reviewed there; see
[Pending changes in the rendered Markdown preview](markdown-preview-changes.md).

## Model

The Monaco working copy stays the only document. There is no draft: the block's textarea writes each input
through to the model, so autosave, dirty state, undo, change tracking and correction capture see ordinary edits.
An open block is one undo step; Escape finishes it and undo reverts it.

```mermaid
flowchart LR
    M[Working copy] -->|activeContent| R[BlockEditor.render]
    R -->|markdownBlocks| B[Keyed block nodes]
    B -->|click / Enter| T[Textarea]
    T -->|replaceLines per input| M
```

## Rendering

`markdownBlocks` parses once and renders each top-level block separately, so reference links still resolve. A
block's HTML is its key: unchanged blocks keep their node, which keeps diagrams hydrated and sanitizes only what
changed. Offsets inside a block are relative, so lines moving above it don't change its key. An HTML block left
open (`<details>`) joins everything up to its closing tag.

The unit of editing is a top-level block, or a list item's own lines (its nested list stays rendered).

### Images

An image, video or `<picture>` source addressed by path, in Markdown or raw HTML, loads from the owning session's
[media route](workspace-http-media.md). A leading slash means the workspace root, as GitHub reads it; any other
address resolves against the previewed file's folder. No address names a path on the host or climbs above the
workspace root. The address is percent-decoded and its query and fragment dropped. An address with a URL scheme
(`https:`, `data:`) or a host (`//example.com/…`) is left to the browser. The media route serves no SVG, so an
SVG addressed by path does not load.

### Maths

`$…$` and `` $`…`$ `` render inline and `$$…$$` or a ` ```math ` fence renders on display, with KaTeX, which
loads with the first document that holds maths. The delimiters are read as GitHub reads them:

- an opening `$` is followed by text, a closing `$` is preceded by text and not followed by a letter or digit, and
  `\$` is a literal dollar, so "$5 and $10" and "$HOME/$PATH" stay prose;
- a `$` inside a code span, an HTML tag or a link never closes a formula opened outside it;
- between `` $` `` and `` `$ `` the TeX is literal, and the form wins over a code span.

KaTeX runs with `trust` off and lengths bounded at 50em, and its output passes DOMPurify. Only the parser's own
output is a formula: raw HTML in the document cannot pose as one. A display block is structural, like a fence: a
new line never ends it. Change review marks words around a formula and never inside one.

A render profile's `math` flag turns this on. The file preview and GitHub-authored prose (pull request
descriptions and comments) have it, since both are written for GitHub's renderer. Agent replies do not: they are
model prose about shells and prices, where a stray pair of dollars would garble a sentence.

## Other writers

An agent can write while a block is open. Every render re-locates the block's exact lines (`relocate`): if they
moved the editor follows; if they're gone the editor closes with a toast, because the other writer's text is
what's on disk. The block's own keystrokes skip rendering entirely.

## Keyboard

Enter opens a focused block (`weavie.editor.previewEditBlock`) and Escape finishes it
(`weavie.editor.previewFinishBlock`). Inside a block, Enter at the end continues the list or adds a block below
(fences, tables and HTML keep a plain newline), Shift+Enter is a newline, the arrows at either end walk to the
adjacent block, and Backspace in an empty block leaves it. A block left empty is removed.

## Limits

Reference definitions and other lines that render nothing have no block; edit them in Source. Review hints and
PR comments are Monaco-only, so stepping to a hint switches the file to Source; Find and Go to Symbol need Source
too.
