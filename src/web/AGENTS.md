# Weavie web UI

Rules for `src/web`, on top of the root [AGENTS.md](../../AGENTS.md).

- **Type comes from roles, never from values.** Chrome has two sizes, `interface.font.size` (13px by default)
  and a badge role 1px smaller (key hints, counts, session names): `font: var(--font-chrome-body | -body-wrap | -badge | -mono |
  -display)`, with `-hero` and `-lead` for landing surfaces only. Content (editor, terminal,
  transcript, composer text) uses `var(--font-content)`, small content text `--font-content-secondary-size`,
  and rendered documents `var(--font-prose)`; only these follow the editor font. Controls, dialog inputs and
  the labels around content are chrome. Emphasis is the same role plus
  `--font-weight-emphasis` (`--font-weight-mono-bold` in the mono face), never a second `font-family`. Raw
  `font`, `font-size`, `font-weight` and `line-height`, and `--font-*` declarations outside `styles.css`, fail
  `biome check`. `em` font sizes live only in prose (`*.prose.css`, `SOURCE_STYLES`); new chrome geometry is
  px, with `em` only where it should scale with the content font. See
  [docs/concepts/design-system.md](../../docs/concepts/design-system.md).
- **Build chrome from the primitives.** Lists and menus use `.ui-row` (a row that names a thing and reports on
  it: `.ui-row-name` over `.ui-row-note`), buttons `.ui-button`, inputs `.ui-field`, textareas `.ui-draft`,
  section headings `.ui-section-label` (the only uppercase style), pills, counts and tags `.ui-badge`, key hints
  `.ui-kbd`, icons `.ui-icon`;
  editor-font-sized surfaces take the `-content` variant. Dialogs are `ModalShell` (its `title` and `actions`) with
  `PromptButton`s; a titled panel is a `.ui-card` with a `.ui-card-tag`, and any other modal surface sits on
  `.ui-scrim` with `--shadow-modal`. Related buttons join in a `.ui-button-group`, with at most one `-primary`
  and one `-danger` action per group. Add the primitive beside the feature class; never restyle a button, row
  or field from scratch, never set a font on a control, and never set a `border-radius` on a card or the
  controls inside one.
- **Alignment and height by construction.** Text beside text aligns on the baseline; an icon or control
  beside text sits in a box one line tall (`.ui-icon`) or is a `.ui-icon-button`, which centre it on the
  text's capitals; never a bare `svg`, and never `align-self` or a nudge on the icon. Rows and controls take
  their height from the row and control tokens — never from `em` padding, a literal height, or
  `align-items: center` over mixed sizes.
  Touch sizes set the primitives' variables (`--row-pad`, `--control-h`, `--icon-button-size`,
  `--pane-head-h`), not `min-height`.
- **UI text is a title and control labels.** Any other line needs a reason: a warning, an input format, a
  limitation, a keyboard hint. No description by default — rename the options instead (data-supplied
  descriptions are exempt). No heading that restates its container. A tooltip is the command name plus its
  shortcut. No "you can", no "please", no trailing period on labels.
- **A visible change is judged as rendered**, by its author before the PR and again in review. Screenshot every
  state it can show, in a light and a dark theme, and look at each one enlarged. Fill it with what the real host
  sends: a field the fixture leaves empty hides what it draws. Include a bound shortcut and the largest interface
  size. An element is level with what it sits beside, within 0.5px and measured, never by eye: an icon with its text
  by `iconsOffText` (`e2e/harness/alignment.ts`), icons in a row by their centres. A card's actions stay in one row
  and no two say nearly the same thing. A control among icons is an icon.
- **Enlarge content by sizing it, never with a CSS scale.** WebKitGTK draws an element on its own layer at 1× and
  stretches that, and an animation anywhere behind the element can give it a layer. `createPanZoom` hands out the
  factor as `--zoom`.
- **Every sentence makes sense to someone who has never read the code.** It names what they know and says what
  happens: "devbox has to update first", not "0.1.3.110 waits for your servers to update".
- **Per-frame and per-keystroke code runs `corepack pnpm run e2e:perf` before pushing.** A change under `src/web/src/editor`,
  or to anything running per scroll frame or keystroke, must pass the render budgets
  (`e2e/functional/editor-render-budget.spec.ts`): forced-layout reads, content-widget churn and stylesheet
  changes, counted per keystroke and per file scrolled into view.
