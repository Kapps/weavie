# Weavie

Agentic code editor that weaves Claude Code, terminal sessions, and full code editing into one workflow.

## VERY IMPORTANT: No backward compatibility

Weavie ships its host and web client together. **Do not preserve backward compatibility with older
clients, builds, or wire-protocol versions unless the user explicitly requests it.** Change both ends
in lockstep and delete the superseded path. Never add capability negotiation, version gates, legacy
adapters, fallback branches, or tests whose only purpose is supporting an older client.

## Concepts

High-level architecture concepts. Each line is the whole idea; follow the link for detail and
load it only when you need it.

- **Claude-facing capability registry** — Weavie embeds Claude Code and exposes its own
  capabilities back to it over the IDE-MCP server, so the user can drive Weavie by talking to
  Claude. Capabilities are *registered* in Core and surfaced as MCP tools: **settings**, **commands**
  (named actions), and **prompts** (bundled instructions an agent starts via `runPrompt`). See
  [docs/concepts/mcp-registry.md](docs/concepts/mcp-registry.md).
- **Settings ownership** — a setting belongs to whoever reads it: the device showing the page (fonts, theme,
  editor options), the machine running the session, or a repo on it. Device settings live at the device's
  home, the host that serves its page, and an agent's settings tools send them there from any session. See
  [docs/specs/settings-ownership.md](docs/specs/settings-ownership.md).
- **Hook bridge** — the spawned `claude` runs a standalone relay binary (`Weavie.HookRelay`, co-located with the host
  by the build) as its hooks — PermissionRequest (the permission gate, fires only when a tool would prompt)
  plus PreToolUse/PostToolUse (the change-tracking feed) — via a per-instance `--settings` file. The relay forwards
  each tool call over a current-user-only named pipe (no token) to the in-process `HookBridgeServer`,
  which records every mutating tool call and returns an allow/deny/pass-through
  decision — letting Weavie observe + gate tools without `--dangerously-skip-permissions`. See
  [docs/concepts/hook-bridge.md](docs/concepts/hook-bridge.md).
- **Host core** — every platform host (Win/Mac/Linux/Headless) is a thin shell over one shared
  `HostCore` (`Weavie.Hosting`) that owns the Core graph, the web-message dispatch, and the session
  set; each shell supplies only its native bits through `IHostPlatform` (bridge, UI-thread marshal, PTY
  launcher, optional window/hotkeys/dialogs). **Add host-facing features to the core, not per-OS** — a
  new web message, push, or session behavior goes in `HostCore` so all four hosts get it at once. See
  [docs/specs/host-core-unification.md](docs/specs/host-core-unification.md).
- **Session-owned message bus** — every loaded session owns an exact `(slot, incarnation)` endpoint
  on both sides of the bridge. Domain messages route to that owner by construction; client selection
  only chooses what to render and never gates state mutation. See
  [docs/concepts/session-message-bus.md](docs/concepts/session-message-bus.md).
- **Operation severity** — every message handler declares what its deadline means: droppable, action failed, session
  critical (a persistent Reload that carries unsaved edits across), or no deadline. A timeout ends one operation, never
  its session or worker; only unresponsive ingress restarts a worker. See
  [docs/specs/message-operation-supervision.md](docs/specs/message-operation-supervision.md).
- **Session file activity** — each loaded session orders completed buffer saves, known file changes/deletions,
  and watcher invalidations through one drainable stream. Facts describe boundaries, never who caused a change;
  review, corrections, spellcheck, and persistence remain separate domain concerns. See
  [docs/concepts/session-file-activity.md](docs/concepts/session-file-activity.md).
- **Multi-repo workspaces** — a workspace is the window: it has a home folder and holds sessions from any
  number of repos. Every session is one worktree of one `Repo`, which owns what a git or repo-settings question
  is asked of (worktrees, setup command, test profile, auto-config, suggestions, corrections); the host has no
  root to ask git about. See [docs/specs/multi-repo-workspaces.md](docs/specs/multi-repo-workspaces.md).
- **Contextual suggestions** — a Core-owned surface for dismissible nudge cards that teach users what
  Weavie can do. Declared once (`SuggestionDefinition`/`CoreSuggestions`), evaluated per repo by
  `SuggestionService` (with a bounded, fail-open manifest probe off the hot path), and rendered as cards;
  acting on one runs a command (never spends model tokens until the user clicks). First instance: the
  `workspace.setup` nudge — have Claude configure the repo's worktree setup command + test profile. See
  [docs/concepts/suggestions.md](docs/concepts/suggestions.md).
- **Built-in workspace auto-config** — when a repo joins a workspace with its setup settings unset, Weavie
  detects the language from a curated, hardcoded catalog (TS/C#/Go/Python/Rust) and writes
  `worktree.setupCommand` + `test.profile` itself — deterministic, zero tokens, instant. The Claude
  setup flow is demoted to the override / unsupported-language fallback. Supersedes the "no bundled
  presets" stance. See [docs/concepts/workspace-autoconfig.md](docs/concepts/workspace-autoconfig.md).
- **Typed ad-hoc inference** — isolated typed queries owned by the session worktree and routed through the live
  configured inference provider/profile. Terminal Claude answers via `claude --print`; any ACP agent
  answers via one transient process and one throwaway session, starved of tools by advertising only typed boolean
  configuration and refusing every agent request. Model/effort values remain provider-native and explicit; Weavie never guesses from
  cost semantics. Strict typed JSON, one attempt, feature-owned failure handling. First consumer:
  convention-aware branch naming, which leaves the field blank for manual input when inference fails. See
  [docs/concepts/ad-hoc-inference.md](docs/concepts/ad-hoc-inference.md).
- **Decision providers** — one choice question over evidence answered with a probability per label by the
  live `inference.decisionProvider`: the agent, OpenAI Decisions, or TypeSafe Jev, the vendors over keys held in the
  host-supplied credential store and connected with Connect Service…. Workflow decisions and the new-session workflow suggestion consume it. See
  [docs/specs/inference-providers.md](docs/specs/inference-providers.md).
- **Agent consultation** — any embedded agent can consult another configured agent by name ("check with
  Astra") through the registry tools `listAgents`/`consultAgent`: a Core-owned model catalog (refreshed at
  startup, on provider changes, and from live sessions — never on a timer) resolves the name, and one transient,
  read-only ACP turn with no Weavie MCP answers it. See [docs/specs/agent-consultation.md](docs/specs/agent-consultation.md).
- **Session messaging** — agents list, read, and message the other sessions on their host through registry tools
  (`listSessions`/`readSession`/`messageSession`), bound to the calling session by construction. Reads come from each
  provider's own saved conversation (ACP journal, Claude `.jsonl`); a message is a prompt, headed with its sender,
  queued into a loaded ACP session. A `/btw` side conversation is a session there too, with its own id.
  Terminal Claude can be read but not messaged. See
  [docs/specs/session-messaging.md](docs/specs/session-messaging.md).
- **Native ACP agents** — the native pane is one provider-neutral ACP client; registry distributions and custom
  commands launch external ACP agents directly, with no private provider protocol inside Weavie. See
  [docs/concepts/native-acp-agents.md](docs/concepts/native-acp-agents.md).
- **ACP conversations** — each ACP session is an owned `AcpConversation` incarnation (endpoint, lifetime,
  output port); replacing one retires the object, so late work can't reach its successor and no
  conversation code takes a generation or session id. `/clear` and Rewind replace it on the running process
  when the agent can close sessions. See
  [docs/concepts/acp-conversations.md](docs/concepts/acp-conversations.md).
- **Background work** — native ACP subagents run as owned read-only `AcpConversation`s adopted from their
  parent's announcement, and AIR async tasks join the root conversation's background work; the pane renders
  a collapsed roster of subagents and tasks with Stop, plus workflow cards, and actions that would end running work confirm first. See
  [docs/specs/background-work.md](docs/specs/background-work.md).
- **Agent blocks** — an ACP agent shows charts and tables in its pane through `showBlock`/`updateBlock`; Weavie
  draws them (ECharts, theme-driven) and keeps only each block's latest state. The tool returns a random token,
  and the conversation that sees it on its own tool row claims that row, so no provider id or ordering is needed.
  Selecting chart ranges, table cells, image regions, or reply text attaches them to the next prompt. See
  [docs/specs/acp-rich-content/design.md](docs/specs/acp-rich-content/design.md).
- **Findings** — an ACP agent pins what it learns with `pinFinding`: a card in the conversation where it was pinned,
  with a one-sentence title that is always visible over evidence the user opens, and a row where it later
  changed. A finding is a block; settings add the user's ask to each prompt. See [docs/specs/findings.md](docs/specs/findings.md).
- **Code walkthroughs** — an ACP agent publishes a guided read of how some code works (`publishWalkthrough`,
  `updateWalkthrough`): stops through whole functions it names by file and line, which Weavie checks against the
  file and keeps copies of, drawn in an editor tab as read-only editors diffed from the first copy. Selecting text
  there asks a `/btw` anchored to it. See [docs/specs/code-walkthroughs/design.md](docs/specs/code-walkthroughs/design.md).
- **Card tabs** — blocks an agent names a `dashboard` on share one journaled card; that card, a `/btw`, or a lone
  block opens in an editor tab showing the same live content at editor width. The strip above the composer lists
  expanded cards; ✕ collapses a card. See
  [docs/specs/card-tabs/design.md](docs/specs/card-tabs/design.md).
- **Learn from corrections** — Weavie uniquely sees the user's *edit over the agent's output*, invisible to
  the model's transcript. Each correction is captured as a discrete event **at the moment the user acts** —
  an editor save that lands over an agent hunk, or a review-UI revert — gated to the lines the agent wrote
  (never by scanning the tree). It rings those per repo and the palette command `Learn From My
  Corrections` (`weavie.learn.fromCorrections`) prefills the corpus into the invoking session's agent to
  propose `AGENTS.md` rules — Weavie stores the signal, Claude does the reasoning (no classifier in Core). A
  contextual-suggestion card nudges once enough accumulate. See
  [docs/specs/learn-from-corrections.md](docs/specs/learn-from-corrections.md).
- **Workflows** — user-defined, agent-authored YAML processes (a tree of stages that run a prompt or skill or hold
  stages, optionally repeated per entry of a list, typed outputs, `if`/`then` decisions answered by a model or the user) that a session runs, started from the new-session composer
  or by an agent with the prompt it reads as `{{run.prompt}}`; Weavie owns the run and the agent does each stage. A
  stage can run on a role (`planner`) the user fills with a model per provider, so workflows name no model. The engine is the standalone `Weavie.Workflows` project; Core holds only adapters. See
  [docs/specs/workflows.md](docs/specs/workflows.md).
- **Design system** — chrome type roles sized by `interface.font.size`, content and prose roles that follow the editor font, and
  layered primitives (row, button, field, section label, key hint, icon box, square card, `ModalShell`) that make
  alignment and height automatic; a Biome plugin rejects raw typography. See
  [docs/concepts/design-system.md](docs/concepts/design-system.md).

## Keyboard-first navigation

Weavie is designed to **encourage keyboard navigation**. Make it as easy as possible for users to
build the habit, and help them discover what's available — an unfamiliar user should be able to learn
the keyboard path for an action just by using the mouse.

- **Every action with a keybinding advertises its shortcut where the user meets it** — a button's
  hover tooltip (e.g. `Accept (Ctrl+Enter)`), a menu item, a palette row. Don't ship a click target
  whose shortcut is invisible.
- **Read the effective binding from the command catalog** (`CommandInfo.keys`, formatted with
  `formatKey`); never hardcode the keys. They're user-overridable in `~/.weavie/keybindings.json`, so
  a hardcoded label goes stale. Unbound commands show just the label.
- **New user-facing actions get a command** (see [docs/specs/commands.md](docs/specs/commands.md)),
  not just an isolated handler — so they're reachable from the palette, user keybindings, and Claude alike.
- **Default keybindings are scarce; reserve them for frequent, core actions.** A niche or occasional
  action ships unbound (palette + user-bindable) — never invent a default shortcut just because it can have one.

## Process supervision

Every **long-lived child process** Weavie spawns (the embedded `claude` TUI, shell panes, language servers,
the dev server) MUST be launched through `ProcessSupervisor` (`Weavie.Core.Processes`) with an explicit
`RestartPolicy` — do not hand-roll `Process.Start`/PTY lifecycle plus restart logic. The supervisor owns
launch, crash-restart with backoff, the crash-loop breaker, and clean teardown; it takes `start`/`stop`
delegates so it works for both PTY children and `System.Diagnostics.Process`. Transient one-shot helpers
(e.g. the hook relay) are exempt. See [docs/specs/process-supervisor.md](docs/specs/process-supervisor.md).

## Failures & CI

- **A failure is yours once it's real and reproducible — especially any red CI check on your PR.
  Always fix errors and CI failures; never wave one off as "not my problem" or "pre-existing"
  because it's outside your change set.** A green pipeline is the bar for done. If a fix is genuinely
  outside your scope or ambiguous, say so and ask — don't ignore it.
- **Never accept a flaky test and hide it — that's a silent fallback.** A skip, a quarantine, a
  retry loop, a loosened assertion, or "re-ran it and it passed" all bury the defect. When you find
  a flake, root-cause it and fix it. See [docs/specs/e2e-flake-policy.md](docs/specs/e2e-flake-policy.md).
- **Never install a fake or stub binary into a shared PATH directory** (e.g. a stub `codex` beside
  node in nvm's bin) — it hijacks the real binary for every other session and the user's live app,
  long after your task ends. Keep fakes under `temp/` and wire them through an isolated test settings store or
  `TerminalController.ResolveClaudeLaunch`, scoped to that test.

## Pull requests

- **Every completed repository change gets a pull request.** After finishing a feature, bug fix,
  refactor, documentation update, or other change, commit it and open a PR for review as the normal
  completion step.
- **Opening a PR is not approval to ship it.** Never merge, squash, land, or otherwise ship a PR
  without the user's explicit approval. Leave it open after checks pass and report its link.

## Custom agents

Four project agents live in `.claude/agents/` — prefer them over reinventing their job inline:

- **`weavie-reviewer`** — reviews a change set for correctness and for the standards below.
  **Invoke it on the result of any non-trivial change before treating the work as done**, and act on
  what it finds. It reviews only your change set, never pre-existing issues (see above).
- **`weavie-architect`** — designs a feature's implementation against Weavie's patterns (Core-first,
  capabilities-as-commands, `ProcessSupervisor`) and returns a blueprint. Use it before building
  anything with real architectural surface.
- **`weavie-tester`** — proves a change works by running the real app, exercising the scenarios a PR
  should cover, and recording a video that **shows the feature in action** as evidence. **When
  running in a remote (sandbox) environment, invoke it to validate any change before treating the work
  as done** — there it can build the host and drive the full stack; locally it's optional. **Always
  transcode each recorded `.webm` to Linux-friendly H.264 MP4** with `ffmpeg -i <clip>.webm -c:v
  libx264 -crf 20 -preset medium -pix_fmt yuv420p -movflags +faststart -c:a aac -b:a 128k
  <clip>.mp4`. Relay each `.mp4` as a **repo-relative path** (e.g.
  `src/web/e2e/.recordings/<clip>.mp4`, not an absolute `/home/...` path) so Weavie renders it as a
  clickable, viewable link — one path per line with a one-line label of what it shows.
- **`product-strategist`** — proposes features that fit the product thesis. Use it when deciding
  *what* to build, not *how*.

## Integration testing

Regressions live in **our** code, not the model's. Full-stack tests stub `claude` at the process
seam (`TerminalController.ResolveClaudeLaunch`) so a journey through the whole stack (web → WSS →
HostCore → PTY → hook bridge → MCP → render) is **deterministic** — no test ever runs the real model.
**Transport is a harness parameter, not a duplicated suite**:
run the full functional suite on `headless`, only the transport-sensitive delta on `remote`. See
[docs/specs/integration-testing-strategy.md](docs/specs/integration-testing-strategy.md).

## Code standards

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
  [docs/concepts/design-system.md](docs/concepts/design-system.md).
- **Build chrome from the primitives.** Lists and menus use `.ui-row` (a row that names a thing and reports on
  it: `.ui-row-name` over `.ui-row-note`), buttons `.ui-button`, inputs `.ui-field`, textareas `.ui-draft`,
  section headings `.ui-section-label` (the only uppercase style), key hints `.ui-kbd`, icons `.ui-icon`;
  editor-font-sized surfaces take the `-content` variant. Dialogs are `ModalShell` (its `title` and `actions`) with
  `PromptButton`s; a titled panel is a `.ui-card` with a `.ui-card-tag`, and any other modal surface sits on
  `.ui-scrim` with `--shadow-modal`. Related buttons join in a `.ui-button-group`, with at most one `-primary`
  and one `-danger` action per group. Add the primitive beside the feature class; never restyle a button, row
  or field from scratch, never set a font on a control, and never set a `border-radius` on a card or the
  controls inside one.
- **Alignment and height by construction.** Text beside text aligns on the baseline; an icon or control
  beside text sits in a box one line tall (`.ui-icon`). Rows and controls take their height from the row and
  control tokens — never from `em` padding, a literal height, or `align-items: center` over mixed sizes.
  Touch sizes set the primitives' variables (`--row-pad`, `--control-h`, `--icon-button-size`,
  `--pane-head-h`), not `min-height`.
- **UI text is a title and control labels.** Any other line needs a reason: a warning, an input format, a
  limitation, a keyboard hint. No description by default — rename the options instead (data-supplied
  descriptions are exempt). No heading that restates its container. A tooltip is the command name plus its
  shortcut. No "you can", no "please", no trailing period on labels.

- **Do the proper fix, not the smallest fix — and never stage a hack first.** Optimize for the simplest
  correct architecture, not the fewest changed lines. When a defect exposes a broken ownership boundary,
  race-prone protocol, or duplicated source of truth, repair that design and cover its invariants instead of
  adding a local guard that leaves the same class of failure elsewhere. Never propose a quick patch "for now"
  with the real fix deferred: this is agent-driven development — implementation bandwidth is not scarce, so
  effort never justifies the wrong architecture. Prefer designs where the right behavior is automatic:
  ownership, addressing, and lifecycle enforced by construction (types, owned objects, single sources of
  truth) rather than by per-call-site discipline.
- **Minimize lines of code.** Every line is a liability — to read, maintain, and break. Write the
  least code that does the job, prefer the plainest version of it, and delete more than you add when
  you can.
- **No duplication.** Repeated logic is a defect, not a shortcut — the first time you'd copy
  something, extract the shared part to one place (a helper, a base, a single source of truth).
- **Query the authoritative source; never hardcode a copy of it.** When git, the OS, or a config
  already answers a question — which paths are ignored, what's tracked, where a tool lives — ask it,
  don't restate it in a hand-maintained list that silently drifts (a hardcoded ignored-directory list
  beside a real `.gitignore` is a duplication bug, not a shortcut). Encoding genuinely-new knowledge no
  source holds (e.g. the language→setup catalog) is the exception, not license to reinvent one.
- **Change capture never walks the workspace.** Correction and agent-change tracking must be driven by
  provider-reported or already-tracked paths; never read, snapshot, or enumerate every workspace file.
- **No fallbacks.** Never paper over a hang or failure with a safety-net timeout, a cap, or a default
  that hides it. Don't add one unless explicitly asked — the absence of a fallback is the default.
  When a bound is genuinely required, fail loudly *at the surface that meets the user*: a console log
  or any other dev-only sink is still a silent fallback, because the person hitting the limit never
  sees it (e.g. capping a file index at 20k and only logging it leaves files silently unopenable).
  Surface it where the affected user is, or don't impose the bound.
- **Settle a debatable choice with a setting, not a debate.** When two behaviors are both defensible
  and offering both is nearly free, ship the better default plus a Weavie setting for the other — no UI
  beyond the settings registry; users change it by asking their agent.
- **Native AOT-safe code only.** The macOS, Linux, headless, and runner apps ship Native AOT, so shipped code is
  reflection-free: JSON goes through source-generated contracts (`JsonTypeInfo<T>`; bus payloads in `WireJson`),
  and a deserialized type keeps an initializer default only on a `set` property. See
  [docs/specs/native-aot.md](docs/specs/native-aot.md).
- **No nullable injected dependencies.** Don't accept `IFoo? = null`. Provide a `Noop`/`Headless`
  implementation and require the real thing.
- **Past six parameters, look for the missing abstraction.** A constructor or method that takes more than six is
  usually threading values that belong together. Group them into the thing they describe (an environment, a request,
  a services record) and give tests one factory for it, so a new dependency is added in one place and not at every
  call site. Keep a longer list only when the values are unrelated, and say why in the PR.
- **No optional / default-valued parameters.** Banned repo-wide by the `WV0001` analyzer (only
  carve-outs: `CancellationToken` and `Caller*`). Use overloads or the test factory.
- **Enforce, don't suppress.** Strict enforcement is the default; never silence an analyzer or
  warning to make a problem disappear. Ask before any build-config, enforcement, or philosophy call.
- **Per-frame and per-keystroke code runs `pnpm e2e:perf` before pushing.** A change under `src/web/src/editor`,
  or to anything running per scroll frame or keystroke, must pass the render budgets
  (`e2e/functional/editor-render-budget.spec.ts`): forced-layout reads, content-widget churn and stylesheet
  changes, counted per keystroke and per file scrolled into view.
- **Run the formatter before calling a change done.** Web/TS: `biome check --write` (Biome,
  `lineWidth: 100`); .NET: `dotnet format`. Both are CI gates — hand-fixing wrap after the fact, or a
  red check, means it wasn't run.

## File size & single responsibility

Any source file that grows past **300 lines** is a signal to stop and ask whether it's doing too much —
and, if so, split it along its seams. Length isn't the violation; *mixed responsibilities* are. A file that
has clearly outgrown one job (e.g. a window/app class that owns bootstrap **and** the web-message bridge
**and** workspace management **and** JSON building) should be broken into focused files — use `partial`
classes (mirroring `WorkspaceWindow` + `WorkspaceWindow.WebBridge.cs`) or extracted collaborators. Prefer
cohesive ~200-line files over one sprawling one. Don't split a file that genuinely does one thing just to
hit a number.

## Comments & prose

- **Minimal comments, each carrying its own weight.** Prefer self-explanatory code over narration;
  write a comment only when it tells the reader something the code can't. Keep it to 1–2 lines (one
  ideal, two max) — anything longer needs an extremely good reason, so push the detail into the code
  or a linked doc. Public APIs are the exception: XML doc comments are required there (CS1591);
  single-line summaries are fine when they stay readable.
- **State the final state, not the path to it.** Never narrate the order of operations that produced
  something ("first X, then Y, now Z"); say only what it *is* now. Applies to comments, commit
  messages, and docs.

## Output conventions

Keep the repo root clean. Do not drop scratch files, findings, or notes in the root.

- **Intermediate / scratch output** — investigation notes, findings, logs, throwaway
  scripts, experiment results, draft analysis → write to `temp/`. This folder is
  gitignored; nothing in it is committed.
- **Specs & designs** — design docs and technical specs you intend to keep →
  write to `docs/specs/` (one file or folder per spec). These are tracked and reviewed.
- **Concepts** — high-level architecture concepts meant to be loaded on demand →
  write to `docs/concepts/` (one file per concept). Keep the AGENTS.md "Concepts" section to a
  one-line summary + link per concept; the detail lives in the doc.
- **Diagrams in docs** — draw diagrams as Mermaid (` ```mermaid ` fenced blocks), never hand-drawn
  ASCII-art. Applies to specs and design docs.

## Debug & instrumentation flags

- **No buried environment variables.** Tracing, diagnostics, logging, and instrumentation toggles
  must be real **settings** (in the settings system, surfaced via the capability registry), **off by
  default** — never hidden env vars a user can't discover or flip. If a flag is worth having, it's
  worth being a first-class setting. One-off, throwaway diagnosis during development is fine, but it
  does not get committed — nothing buried lands in the codebase.
