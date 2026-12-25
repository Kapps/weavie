# Weavie

Agentic code editor that weaves Claude Code, terminal sessions, and full code editing into one workflow.

## VERY IMPORTANT: No backward compatibility

Weavie ships its host and web client together. **Do not preserve backward compatibility with older
clients, builds, or wire-protocol versions unless the user explicitly requests it.** Change both ends
in lockstep and delete the superseded path. Never add capability negotiation, version gates, legacy
adapters, fallback branches, or tests whose only purpose is supporting an older client.

## Commands

.NET 10 and Node 22. Web commands run from `src/web` through Corepack (`cd src/web`, never `pnpm -C`).

| Task | Command |
|---|---|
| Web setup | `corepack pnpm install` |
| Web typecheck + lint | `corepack pnpm run verify` |
| Web unit tests | `corepack pnpm run test`, one file: `corepack pnpm exec vitest run <path>` |
| Web format | `corepack pnpm run lint:fix` |
| Host build | `dotnet build src/Weavie.Headless` |
| .NET tests | `dotnet test tests/Weavie.Core.Tests --filter "FullyQualifiedName~<Class>"` (one project per area under `tests/`) |
| .NET format | `python3 .github/scripts/dotnet-solution.py format`, from the repo root |
| One e2e spec | `corepack pnpm exec playwright test --project=headless e2e/functional/<spec>.spec.ts` |

- **End-to-end tests are slow: run only the specs that cover your change.** The suite is 160+ specs on one
  worker. CI runs all of it, sharded, on Linux for every PR, and on the other platforms for a stable
  release; never run the full suite locally.
- **e2e serves built output.** After any web change run `corepack pnpm run build` and then
  `dotnet build src/Weavie.Headless`, or the spec runs against the old page. A fresh worktree also needs
  `dotnet build tools/Weavie.FakeClaude` and `dotnet build tools/Weavie.FakeAcp`.
- **Read a gate's exit code.** A check piped through `tail` or `head` always passes.
- The macOS and Windows hosts build only on their own OS; CI covers them.

## Concepts

One sentence per concept. Read the linked doc before working in that area.

- **Capability registry** — Weavie exposes settings, commands and prompts to its embedded agent as MCP tools,
  registered once in Core. [docs/concepts/mcp-registry.md](docs/concepts/mcp-registry.md)
- **Settings ownership** — a setting belongs to whoever reads it: the device showing the page, the machine
  running the session, or a repo. [docs/specs/settings-ownership.md](docs/specs/settings-ownership.md)
- **Hook bridge** — the spawned `claude` runs a relay binary as its hooks, so Weavie observes every
  tool call and gates the ones that would prompt, without skipping permissions. [docs/concepts/hook-bridge.md](docs/concepts/hook-bridge.md)
- **Host core** — every platform host is a thin shell over one shared `HostCore`; **add host-facing features
  to the core, not per OS**. [docs/specs/host-core-unification.md](docs/specs/host-core-unification.md)
- **Desktop updates** — each desktop app verifies, downloads and swaps in its own newer build as it quits; the runner
  has a separate updater. [docs/specs/desktop-updates.md](docs/specs/desktop-updates.md)
- **Session-owned message bus** — every loaded session owns an exact endpoint on both sides of the bridge;
  selection chooses what to render and never routes or gates a mutation.
  [docs/concepts/session-message-bus.md](docs/concepts/session-message-bus.md)
- **Operation severity** — every message handler declares what its deadline means; a timeout ends one
  operation, never its session. [docs/specs/message-operation-supervision.md](docs/specs/message-operation-supervision.md)
- **Session file activity** — each session orders saves, file changes and watcher invalidations through one
  drainable stream of facts. [docs/concepts/session-file-activity.md](docs/concepts/session-file-activity.md)
- **Workspaces** — a window is a workspace, recognised on every machine by its main repo's `origin`; a runner serves many,
  each in a worker process of its own. [docs/specs/workspaces.md](docs/specs/workspaces.md)
- **Multi-repo workspaces** — a workspace holds sessions from any number of repos; git and repo-settings
  questions are asked of a session's `Repo`, never of the host.
  [docs/specs/multi-repo-workspaces.md](docs/specs/multi-repo-workspaces.md)
- **Contextual suggestions** — dismissible nudge cards declared once in Core; acting on one runs a command.
  [docs/concepts/suggestions.md](docs/concepts/suggestions.md)
- **Workspace auto-config** — a repo joining a workspace gets its setup command and test profile from a
  hardcoded language catalog, with no model call. [docs/concepts/workspace-autoconfig.md](docs/concepts/workspace-autoconfig.md)
- **Typed ad-hoc inference** — isolated one-shot typed queries answered by the session's configured provider,
  strict JSON, one attempt. [docs/concepts/ad-hoc-inference.md](docs/concepts/ad-hoc-inference.md)
- **Decision providers** — one choice question over evidence, answered with a probability per label by the
  configured decision provider. [docs/specs/inference-providers.md](docs/specs/inference-providers.md)
- **Agent consultation** — an agent consults another configured agent by name through
  `listAgents`/`consultAgent`. [docs/specs/agent-consultation.md](docs/specs/agent-consultation.md)
- **Session messaging** — agents list, read and message the other sessions on their host through registry
  tools. [docs/specs/session-messaging.md](docs/specs/session-messaging.md)
- **Native ACP agents** — the native pane is one provider-neutral ACP client, with no private provider
  protocol inside Weavie. [docs/concepts/native-acp-agents.md](docs/concepts/native-acp-agents.md)
- **ACP conversations** — each ACP session is an owned `AcpConversation`; replacing one retires the object, so
  no conversation code takes a generation or session id.
  [docs/concepts/acp-conversations.md](docs/concepts/acp-conversations.md)
- **Session agent controls** — a session owns its model, options and permission mode and sits on a role; a pick never
  reaches another session. [docs/specs/session-agent-controls.md](docs/specs/session-agent-controls.md)
- **Background work** — subagents run as owned read-only conversations and async tasks join their root
  conversation's background work, both shown in a roster with Stop. [docs/specs/background-work.md](docs/specs/background-work.md)
- **Armed scripts** — an agent arms a shell script that Weavie runs with no model, calling Weavie through the `weavie`
  CLI and waking the agent only when needed, or arms a saved entry of the personal or repository script library by
  name; the engine is the standalone `Weavie.Scripts` project.
  [docs/concepts/armed-scripts.md](docs/concepts/armed-scripts.md)
- **Agent blocks** — an agent shows charts and tables in its pane through `showBlock`/`updateBlock`.
  [docs/specs/acp-rich-content/design.md](docs/specs/acp-rich-content/design.md)
- **Findings** — an agent pins what it learns through `pinFinding`; an exchange's findings read as one card, one at a time.
  [docs/specs/findings.md](docs/specs/findings.md)
- **Code walkthroughs** — an agent publishes a guided read of whole functions, drawn in an editor tab.
  [docs/specs/code-walkthroughs/design.md](docs/specs/code-walkthroughs/design.md)
- **Card tabs** — blocks sharing a `dashboard` form one card that opens in an editor tab.
  [docs/specs/card-tabs/design.md](docs/specs/card-tabs/design.md)
- **Review chapters** — a review of a pull request or a diff can be read as named chapters, bottom-up: one model
  call on the session's own agent makes the plan, which is saved and never reshuffled.
  [docs/specs/review-chapters.md](docs/specs/review-chapters.md)
- **Learn from corrections** — each user edit over agent output is captured when the user acts, gated to the
  lines the agent wrote, and offered to the agent to propose rules.
  [docs/specs/learn-from-corrections.md](docs/specs/learn-from-corrections.md)
- **Workflows** — user-defined YAML processes of stages that a session runs; the engine is the standalone
  `Weavie.Workflows` project. [docs/specs/workflows.md](docs/specs/workflows.md)
- **Design system** — chrome type roles and layered primitives that make alignment and height automatic; the
  rules are in [src/web/AGENTS.md](src/web/AGENTS.md).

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

Project agents live in `.claude/agents/` — prefer them over reinventing their job inline:

- **`weavie-reviewer`** — reviews a change set for correctness, for UX design and alignment, and for the standards
  below; hand it screenshots of every state of a visible change. **A change
  that alters logic or behaviour, or is more than a few lines of simple edits, is reviewed once before
  the work is done**, whatever kind of file it touches: by a running workflow's review stage, or by this
  agent when no workflow is running — never both. A small mechanical edit with no change in logic or
  behaviour needs no review.
- **`weavie-architect`** — designs a feature's implementation against Weavie's patterns and returns a
  blueprint. Use it before building anything with real architectural surface.
- **`weavie-tester`** — proves a change works by running the real app, exercising the scenarios a PR
  should cover, and recording a video that **shows the feature in action**. **Invoke it for a new
  feature or a change that meaningfully alters what a user sees or does**; a typo, a small fix, a
  refactor, docs or CI configuration gets no video. Relay each `.mp4` path it reports as it gives it,
  one per line with its label.
- **`weavie-behavior-auditor`** — scans a range of landed commits for cost-pathological approaches and
  cross-session misroutes that per-change review misses.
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

Web UI has its own rules: read [src/web/AGENTS.md](src/web/AGENTS.md) before editing under `src/web`.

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
- **Run the formatter before calling a change done.** Both formatters in [Commands](#commands) are CI
  gates — hand-fixing wrap after the fact, or a red check, means it wasn't run.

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
