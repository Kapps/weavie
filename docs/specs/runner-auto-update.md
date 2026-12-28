# Runner auto-update

**Status:** implemented.

The runner (`src/Weavie.Runner`) is a long-lived daemon on a dedicated box. Today it runs whatever
build it was started from, forever; getting a new version means SSH-ing in, rebuilding, and
restarting by hand. This spec makes the **workers** (`Weavie.Headless`, one per open workspace, the processes that
actually change day-to-day) auto-update from the selected stable or latest channel, while the **runner itself stays on
its version until restarted** — deliberately.

## Design principle: update the workers, not the updater

A self-updating runner (symlink flip + exit 0 + external supervisor restart) has a fatal flaw: when
the *new* version crashes on startup, nobody is alive to roll back — a headless box bricks until
someone SSHes in. Inverting it dissolves the problem:

- The runner — a thin, rarely-changing control plane — keeps executing its current version and
  **supervises the swap**. A new worker that crash-loops is observed by old, known-good code
  (`ProcessSupervisor`'s breaker), which rolls back to the previous version. Rollback is a
  supervised decision, not a dead-man's switch. No external supervisor (systemd) is required.
- The worker bundle is where merges land (`Weavie.Core`/`Hosting`/`Headless` + the web UI, which
  the worker serves itself), so worker-only updates cover the code that actually moves.
- The runner still upgrades **lazily**: the downloaded bundle contains both binaries, and a
  managed install launches the runner through the `current` symlink — any restart (manual or
  crash) comes up on the newest version. "Runner keeps its version until restarted" is the
  implementation, not a policy.

```mermaid
sequenceDiagram
    participant GH as GitHub (rolling prerelease)
    participant R as Runner (old version, stays up)
    participant W1 as Worker (old version)
    participant W2 as Worker (new version)
    participant C as Client (browser)
    R->>GH: poll: newer green-main build?
    GH-->>R: build N, asset digest
    R->>GH: download + verify → versions/N/
    R->>W1: POST /control/drain (worker token)
    Note over W1: waits for safe sessions and two minutes without user input, then exits 0
    W1-->>R: exit 0
    R->>W2: spawn from versions/N/ (same WorkspaceBackend: port + token)
    C->>W2: WS reconnect (existing backoff loop)
    W2-->>C: buildNumber in bootstrap → stale tab reloads
    Note over W2: claude sessions resume via ClaudeSessionStore
```

## Version identity and release channels

`Directory.Build.props` stamps the public `VersionPrefix` separately from the integer `BuildNumber`.
The informational identity is `major.minor.patch.build` (for example `0.2.1.1507`), shown by the host
and injected into `__WEAVIE_SHELL__.buildNumber`. The integer build remains the `versions/<N>/`
directory key and update ordering identity; public minor/major bumps never reset it.
The web bootstrap comes from the same worker that serves its assets.

The [release strategy](releases.md) defines source selection, public-version bumps, validation,
GitHub Releases, and channel promotion. The runner supports `--auto-update [stable|latest]`:

- Omitted flag: updates off. Bare flag: stable.
- Stable resolves the `stable` annotated-version pointer and downloads that immutable `vX.Y.Z`
  release's runner bundle. Only manual releases advance stable after all platform checks pass.
- Latest downloads the rolling `main-latest` prerelease, which contains every desktop archive and the
  runner bundle after green main CI. It advances only when every platform packages. It also supports manually selected main-history sources.
- Both channels use `release.yml`'s run number as one shared build sequence. Selecting a channel
  with an older build does not downgrade; status explains that it is waiting for a newer release.
- `.github/workflows/release.yml` publishes `Weavie.Runner` with `Weavie.Headless` staged into
  `worker/` and web `dist` bundled. One artifact is the complete deploy.
- The bundle carries a small `manifest.json`: `{ buildNumber, spawnContract }`, written by the
  publish itself (an MSBuild target — CI never hand-assembles it). `spawnContract` is a generation
  integer declared once (`SpawnContractVersion` in `Directory.Build.props`) and compiled into both
  runner and worker assembly metadata, so the manifest, launcher, and control server share one value.
- The asset **is the managed layout**: a tarball extracting to `versions/<N>/…` plus a `current`
  symlink. Installing — with or without any intent to auto-update — is extracting it into
  `~/.weavie/runner/` and launching `current/Weavie.Runner`; the auto-updater manages the same
  layout a manual install creates, so there is no separate bootstrap step and no installer.

The runner polls the Releases API for a build number above its staged-latest, honoring rate limits
(unauthenticated: 60 req/h; the fixed cadence stays well under it).

## Disk layout & version resolution

```
~/.weavie/runner/
  versions/
    1412/            # full publish bundle: Weavie.Runner, worker/Weavie.Headless.dll, wwwroot, …
    1418/
  current -> versions/1418/     # what a runner (re)start executes; re-pointed after verify
  state.json                    # staged, confirmed-good, and bad build numbers
```

- The layout is not auto-update-specific: with `--auto-update` **off**, a runner launched from
  `current` runs that version until someone extracts a newer tarball or restarts it — workers
  spawn from its co-located `worker/` via the existing probe, unchanged. The flag only adds the
  poller on top of the same layout.
- The release tarball intentionally has no mutable `state.json`. On first open, the runner validates
  and adopts the build selected by `current`; `current` is also authoritative after a crash between
  its swap and the state write. Version directories are immutable: staging reuses an existing build
  only when its manifest and worker are valid, and never deletes it. The `current` symlink itself is
  replaced with an atomic rename.
- Downloads land in a temp dir and move into `versions/<N>/` only after the asset digest verifies
  against the API's `digest` field — never a partially-extracted version dir.
- **Workers are always spawned from a concrete, resolved version path** — never through the
  `current` symlink. The worker's `AppContext.BaseDirectory` is where it serves `wwwroot` from
  (`src/Weavie.Headless/Program.cs`), per request; a worker running "through" the symlink would
  start serving the *new* web assets the instant `current` is re-pointed, while still running the
  *old* backend — an asset/bridge mismatch the reload signal cannot fix. `HeadlessLauncher` takes
  a spawn-time path provider (a required `Func<string>`; no optional param) that returns the
  staged version's real `worker/Weavie.Headless.dll` path.
- **The hook relay is the deliberate exception** to "never through `current`": the Claude
  `--settings` file bakes the relay through the symlink — `<root>/current/worker/weavie-hook-relay`,
  via `ManagedRunnerLayout.CurrentRelayPath` — *not* the worker's resolved version dir. A claude can
  outlive the worker that spawned it (a detached `claude daemon`, or one not relaunched on the
  bounce) and would otherwise hold a hook path into a since-pruned version dir — a dangling
  `weavie-hook-relay: not found` on every hook. The relay is version-independent (it forwards over a
  per-hook named pipe), so riding `current` is safe; the accepted cost is that a backwards-incompatible
  relay change needs the surviving claude restarted.
- Retention: the confirmed-good version plus the staged one; older dirs are pruned only when no
  live process (runner *or* worker) was spawned from them, and pruning is logged with the freed
  path. The rollback target is derived from `state.json` — no second symlink to keep in sync.

## Update flow

The runner owns orchestration; every step that touches the worker's lifecycle runs **behind
`BackendManager`'s existing `_gate`** (new methods on it, e.g. `RestartInPlace`), because
`Ensure()` fires whenever its workspace is opened and must not race the updater into disposing the supervisor
or replacing the backend/port. When auto-update manages the backend, `Ensure`'s `Failed` branch no
longer re-provisions — the updater owns that transition and **preserves the `WorkspaceBackend`'s
port and token**, which is what keeps reconnecting tabs authenticated and forwarded across the swap.

Each open workspace has a worker of its own and goes through steps 2–6 by itself, when its own sessions are quiet. Until
then it stays on the old build. The staged build is confirmed good once every running workspace has passed probation on
it. A workspace that worked before and fails on it marks the build bad, so no other workspace takes it from then on. The
status page shows the workspace that needs a person most.

1. **Poll** (only when `--auto-update` is on): a release build number above the staged one →
   download, verify digest, and compare `manifest.json`'s `spawnContract` with the runner's exact
   generation. Only an exact match is staged or applied; every mismatch is rejected. See *Version skew*.
   Polling continues while an update waits to drain: a newer build staged meanwhile is the one the restart
   spawns. Staging never runs between a restart and its confirmation, so a confirmation always checks the
   build its restart spawned; a build staged after one starts its own update.
2. **Announce**: the runner tells the worker an update is staged; the worker pushes an
   *update-pending* state to connected clients.
3. **Drain**: the runner requests drain on a token-gated worker control endpoint. The worker owns
   the gate, and draining never asks the user to confirm anything — updates apply automatically at
   the first quiet moment. A startup `503` from the worker is retryable: the process is running but
   its Core graph is not ready to drain yet. It has two phases:
   - **Pending** — the box is busy or received user input within the last two minutes. Everything
     keeps working normally; new input is allowed and renews the wait. A passive *update pending*
     indicator names what is holding the update. There is **no drain timeout** — a busy box holds the
     update until quiet, and *restart now* (a command) lets the user accelerate; it is never automatic.
     Restart-now refuses while a restart would end work (every hold but recent input), naming the
     sessions; the page turns the refusal into a confirm that lists them, and consent re-runs it with
     `interrupt: true`, which restarts at once.
   - **Manual** (`--manual-restart`) — the runner requests `/control/drain/manual`, and the worker stays
     pending whatever the sessions do: the update is downloaded and staged, and only restart-now applies it.
   - **Restarting** — the moment the gate is satisfied, the worker **stops forwarding input** and
     pushes a *restarting* state the client renders as a full-UI blocking overlay ("Updating…"), then
     exits `0`. The browser preserves pending structured-composer text per session across the reload.
     The overlay spans exit → reconnect → reload-when-stale → dismiss, typically a few seconds; it is
     the visible surface of the server-side input stop.

   The gate is: **no session `Working`, `NeedsInput`, or `Waiting`** — `Working`/`NeedsInput` is an
   in-flight turn or a pending permission prompt whose tool call a kill would discard; `Waiting` is a
   turn that *ended* but armed a self-continuation that a restart would destroy (see below); `Watching`, an idle
   session with a live armed script, does not hold it, since scripts survive the restart — **no shell
   pane with a foreground job**, **no worktree setup or teardown command running** (setup runs once per worktree, so
   one that a restart ends leaves it half set up), and **no user input within the last two minutes**. Input admission and
   commit share the same Core lock: either input lands first and renews the hold, or commit freezes first
   and rejects it. Notes on the gate:
   - There is no aggregate today — `SessionStatusMachine` is per-session and the loaded-session
     set is private to `HostCore`. The gate is a new Core-owned seam (all hosts get it). The
     foreground-job check is a small PTY-shim addition.
   - `Starting` **drains**: it's the machine's initial state (a claude pane with no activity yet —
     including a worker no client has connected to, which sits at `Starting` indefinitely), has no
     in-flight turn, and resumes deterministically.
   - `Waiting` **holds**: a turn that ends with a pending one-shot scheduled wakeup or an in-flight
     background task looks `Idle` but will resume itself, and a restart kills the pending step (the
     motivating incident: an overnight "wait 15m then check CI" loop restarted away, and — nothing
     connected to resume it — a night of progress was lost). `SessionStatusMachine` reads it straight
     from the `Stop` hook's two registries: a `session_crons` entry with `recurring:false` (a one-shot
     wakeup; `ScheduleWakeup` / a dynamic loop) or any in-flight `background_tasks` entry. A
     `recurring:true` cron is **excluded** — a standing routine survives the restart and would hold the
     update forever. `Waiting` clears the instant a turn ends with those registries empty.
     A native ACP session has no `Stop` hook; it rests on `Waiting` while its background work runs
     (docs/specs/background-work.md). Observed against claude-agent-acp 0.109: a watch (`Monitor`) and a
     backgrounded command are announced as tasks, and a cron, one-shot or recurring, fires again after
     `session/load`. A `ScheduleWakeup` is announced by nothing and never fires after a reload, so Weavie
     holds it as a task itself.
     A background task that finishes after its prompt keeps the session on `Waiting` until the turn in
     which Claude answers it starts, since Claude announces that turn only after the task has ended.
     A session whose workflow run owes the agent its next turn, or is deciding where to go, also rests on
     `Waiting` until the agent takes that turn or the run stops for the user.
   - **Background shell jobs** (`&`, `nohup`) are invisible to the foreground check and die at
     restart; the pending indicator says so.
   - Terminal-generated device-query replies do not count as user input. Programmatic composer prefill
     does not count either; only actual textarea input does.
4. **Restart**: the runner sees the clean exit and respawns the same `WorkspaceBackend` from the
   staged version. `ProcessSupervisor` supports this — a clean exit under `OnFailure` lands in
   `Idle`, and `Start()` runs again from there — but the update path must go **`Stop()` →
   `Start()`**: only `Stop()` clears the crash-history window, and a rollback that skips it would
   inherit the bad version's crashes and insta-trip the breaker on the known-good version.
   The drain callback signals the Generic Host's `ApplicationStopping`; Headless's lifetime wait
   must drive `StopAsync` through `ApplicationStopped` so the worker process can actually exit.
   The worker closes its listener before it disposes its sessions, so the health monitor treats refused
   connections from a generation that accepted a drain as its exit, not a hang, and lets that disposal finish.
5. **Confirm**: the runner requires `/control/status` to report the exact staged build and spawn contract,
   then requires `/control/health` to remain healthy on that same process generation through the supervisor's
   probation window with no active message operation. Only then is the build confirmed-good in `state.json`.
   A missing/malformed endpoint, identity mismatch, failed health probe, clean early exit, or crash all reject
   that generation through the same supervisor breaker. The runner never speaks the bridge; confirmation is an
   HTTP control-plane probe.
6. **Recover**: claude sessions resume through the existing `ClaudeSessionStore` / `--resume`
   machinery (`docs/specs/claude-session-resume.md`, implemented, including failed-resume
   self-heal). Recovery is **conversation-lossless, rail-lossless, and editor-state-lossless**:
   - The loaded/active rail state is restored from a per-workspace overlay (`SessionStore`,
     `~/.weavie/workspaces/<id>/sessions.json`): every worktree session that was loaded comes back
     loaded and `--resume`s, and the session that was active comes back active — the box returns as
     the user left it, zero clicks. The git-reconciled worktree set stays the source of truth; the
     overlay only records which of those were live and which was active, so a worktree removed
     out-of-band is simply not restored. See `src/Weavie.Hosting/HostCore.SessionState.cs`.
   - Every slot persists its editor tabs and view state in `sessions.json`; reloaded runtimes restore
     their own editor state without a privileged workspace session.
   - Shell *processes* die — the shells themselves and any background jobs; foreground jobs can't
     be hit by an automatic drain (the gate blocks on them), only by an explicit *restart now*.
     Server-side scrollback replays faded from the on-disk log.

## Failure & rollback

- New worker **fails health probation**: the supervisor's breaker trips. When a distinct same-contract confirmed
  bundle exists, the runner records the release digest as bad and restores that bundle via `Stop()` → `Start()`.
  Otherwise it leaves the worker terminal; restarting the runner or installing a matching bundle is the explicit
  retry boundary.
- **Download/verify failure**: staged state is unchanged; the failure is surfaced on the runner status
  page and the next poll retries.
- **A runner restarted mid-update** confirms the worker `Ensure()` already spawned without another
  drain/restart. The launch argument and status identity enforce the exact contract before confirmation.
- **The tab cannot report a dead worker**: if the rollback build also fails to start, connected
  tabs have no server left to learn from (the overlay persists over the reconnect loop); the truth
  lives on the runner status page, which names the failure. Browser polling never constructs a new
  supervisor or clears its breaker.
- The authenticated runner root redirects straight into a healthy worker. Attention-worthy updater states
  (`error`, `failed`, `rolled-back`, or a behind runner) instead remain on that status page. The clean
  **Open Weavie** link is available when a worker is running.
- Nothing prunes a version any live process was spawned from.

## Client experience

- The existing WS reconnect loop (`src/web/src/bridge.ts:783`) rides out the bounce: same worker
  port and token, capped backoff, `ready` re-push on reconnect. Because the update path preserves
  the `WorkspaceBackend` rather than falling through to `Ensure`'s re-provision (which would replace
  the endpoint underneath the swap), a reconnecting tab needs no new credentials.
- **Version reload**: the client compares the `__WEAVIE_SHELL__.buildNumber` it booted with
  against the one the reconnected worker's bootstrap push reports; a mismatch (a tab from before
  the update) force-reloads, picking up the new assets from the same origin. Dev builds all stamp
  the same number, so dev never reload-loops.

## Surfacing (no silent states)

Per the no-silent-fallback rule, every update state the user could care about is visible where the
user is:

- *Update pending — waiting on <the busy thing>* (a working session, an open permission prompt, a
  session waiting on a scheduled task, a foreground shell job, or recent keyboard input; background
  jobs will be terminated) — a passive indicator in the web UI with a *restart now* action. An automatic
  update never requires confirmation: the indicator informs, and restart-now accelerates. Restart-now is a
  **command**, not a bespoke button; it confirms only when it would end running work.
- *Updating…* — the full-UI blocking overlay from the restart commit through reconnect/reload.
- *Updated to build N* / *rolled back from build N* — web UI notice + runner status page.
- *Runner is behind (build R < N) — restart the runner to apply* — runner status page; runner staleness
  is otherwise invisible by design.
- *Worker contract mismatch — install/restart the matching runner bundle* — no mismatched bundle is staged.

## Version skew: the spawn contract

Runner and worker must agree exactly on the launch surface: the argv contract
(`--remote --port --bind --workspace --runner --spawn-contract`, without `--workspace` for the home screen), the worker's
token as the first line of its standard input, and the bridge/control endpoints on
the given port. A worker serves one workspace, under a path of the runner's address. The contract also
covers the files workers share under `~/.weavie`, listed in [workspaces.md](workspaces.md): during an update two builds use them at once, so a change to a shared
file's format needs a new contract. The runner passes its compiled generation at
every spawn; Headless rejects a missing or different generation before startup, and `/control/status`
reports the worker's compiled generation for runtime confirmation.

A same-contract bundle can drain and hot-swap its worker. The updater refuses every other contract before
staging, and rollback refuses a different-contract target. Install and restart the matching whole bundle when
the contract changes.

There is no compatibility protocol or mixed-version mode.

The page/worker bridge evolves additively during the same rolling swap. Each socket negotiates its ready
replay protocol through `host-info`: workers that advertise protocol 1 must send the correlated replay-tail
marker, while an absent field identifies a legacy worker whose `host-info` completes connection setup. The
client never carries that decision across reconnects because the next worker may be a different build.

## Configuration

Runner CLI/env surface, matching the existing `RunnerOptions` pattern (args → env → default):

- `--auto-update [stable|latest]` — omitted: off; bare flag: stable; explicit channel: that feed.
- `--manual-restart` — with `--auto-update`: download and stage updates, apply one only on restart-now.
- `~/.weavie/credentials/runner-github.key` — a GitHub token, required for a private repo; anonymous
  otherwise.

Poll cadence is fixed (15 min) — a knob would be a liability before anyone needs it.

## Implementation seams

- **Worker drain gate (Core-first):** a `HostCore` drain seam — public busy aggregate over the
  loaded sessions' `Status`, the shells' foreground-job probe (PTY shim: `tcgetpgrp`), and monotonic
  recent-input timestamps, plus the commit-phase input stop, pending/restarting pushes, and a
  drain-complete callback — so every host gets it. HTTP surface: token-gated `/control/drain` + `/control/status`
  (reports `BuildNumber`) in `src/Weavie.Headless/Program.cs`, covered by its existing
  default-deny middleware; exit via `IHostApplicationLifetime.StopApplication`. Status reports the worker's
  compiled spawn contract; contract 3 requires the authenticated `/control/health` endpoint, where a responsive worker with a timed-out operation answers 200 with `lastFailure`: left running, but not confirmable.
- **Runner:** `UpdatePoller` + `VersionStore` (layout, `state.json`, symlink, realpath resolve);
  orchestration methods on `BackendManager` behind `_gate`; `HeadlessLauncher` takes the
  spawn-time path provider; `RunnerOptions` gains the two flags; `RunnerStatusPage` surfaces
  attention-worthy states.
- **Tests:** drain gate at the `HostCore` seam with deterministic recent-input time; supervisor
  `Stop()`→`Start()` crash-history hygiene against `ISupervisorClock`; `BackendManager`
  restart-in-place vs a concurrent `Ensure`; full journey (drain → respawn → reconnect → chip
  reload → `--resume` arg asserted) on `headless`.

## Out of scope (deliberately)

- **Runner self-restart** (even in the zero-workers window) — reopens the unsupervised-swap
  problem for marginal gain; revisit if runner staleness becomes a real pain.
- **PTY survival across worker restarts** (fd handover / broker process) — drain + `--resume`
  makes worker bounces conversation-lossless, which is the bar v1 sets.
- **Worktree-session view-state durability** (open editor tabs) — specified in
  `docs/specs/remote-sessions.md`, unbuilt, and an independent improvement.
- **Non-Linux runners** — the release pipeline ships `runner-linux-x64` and `runner-linux-arm64` only
  (`.github/runner-platforms.json`); a runner updates from the bundle matching its own runtime identifier.
  A manually selected source whose updater downloads only the x64 bundle yields an arm64 bundle that cannot
  update itself.
