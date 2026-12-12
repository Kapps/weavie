# Desktop auto-update

**Status:** proposal — research done, not built. Open decisions are listed at the end.

The desktop apps (Linux, macOS, Windows) have no update path. A client must run the exact build of every
worker it connects to, and a runner with `--auto-update` moves its worker on every few days, so each update
breaks its remote clients until each user downloads the new archive by hand. This spec makes the desktop
app update itself from its release channel. The runner keeps itself current the same way, so two sides on
one channel converge; the client never chases a runner's build.

## Why not a notice with a download link

A notice fixes nothing on its own: the user still finds the asset, quits, extracts over the install, and
on macOS clears quarantine, every few days. Everything a notice needs (feed, asset lookup) is a prefix of
the full design, so the notice is one step of the build, not a separate product.

## Shape

```mermaid
flowchart LR
    subgraph Core [App updater in Core, one per process]
        C[Check the channel feed] --> D[Download + verify]
        D --> G[Gate over every window's HostCore: quiet, or Restart now]
    end
    G -->|exit| S[Swap the install, relaunch at the same place]
```

- **One app updater per process, in Core.** Checking, downloading, verifying and the restart gate are the
  same on every OS ([host core](host-core-unification.md)). macOS and Windows run one `HostCore` per
  window, so the updater is an app-level service the host constructs once; its gate is the union of every
  live core's drain holds (`src/Weavie.Hosting/HostCore.Drain.cs`). The runner-managed worker never
  constructs it, because the runner owns the worker's updates.
- **The swap runs outside the app**, after it exits. Who performs it is the first open decision:
  [Velopack](#swap-option-a-velopack) or [our own helper](#swap-option-b-our-own-helper).

## Channel

The client follows one channel and never installs a build lower than its own.

- **Builds carry their channel.** The release stamps the channel next to the version, so a client knows
  the channel it came from. Dev builds (`0.1.0.0`) have none and never update.
- **The mismatch banner** (`src/web/src/App.tsx:2254`) gains *Update now* when the client's channel has a
  newer build; otherwise it names the runner as the side to update, as today.

## Restart

- The app updater's gate decides when: no working, waiting or prompting session in any window, no
  foreground shell job, no recent input. Recent input counts what the page sends to **remote** sessions too,
  which today never reaches the local core.
- The same pending/restarting UI and `Restart now` command apply to the local backend.
- Local sessions resume through the existing session restore; remote sessions keep running on their runner
  and reconnect. Every open workspace window is reopened, which launch does not do today (it reopens the
  last workspace only).

## Settings

| Key | Owner | Values | Default |
|---|---|---|---|
| `update.channel` | Device | `stable`, `latest`, `off` | the build's stamped channel; `off` for dev builds |
| `update.apply` | Device | `whenQuiet`, `manual` | `whenQuiet` |

Device-owned settings live on the desktop's embedded host, the thing being updated.

## Verification

The release job signs the channel's feed file with an ECDSA P-256 key; the public key is compiled into
the app and the runner. A client verifies the signature, then each download's sha256 against the signed
feed, never against the release API's digest. This also closes issue #208's unsigned-bundle finding for the
runner. Rotating the key ships the new public key one release before the release that signs with it.

## Swap option A: Velopack

[Velopack](https://github.com/velopack/velopack) (MIT) packages the app, ships its own per-OS update helper,
and replaces the install. Measured in `temp/` against a Native AOT build: the library compiles with no AOT
warnings, and an installed build found, applied and relaunched into a newer one.

| | With Velopack |
|---|---|
| Linux | One `.AppImage` replaces the tarball. The app runs from a new `/tmp/.mount_…` folder each launch, so the hook relay, MCP proxy and `weavie` CLI move to a stable folder under `~/.weavie`, the desktop entry names `$APPIMAGE`, and spawned shells get the launcher's `PATH`/`APPIMAGE`/`APPDIR` additions stripped. Needs `fusermount`. |
| Windows | `Setup.exe` installs per user into `%LocalAppData%\Weavie` (no admin, Start-menu entry) and replaces the zip. |
| macOS | A `.pkg` and a zip of the `.app`; the `.app` is replaced on update. |
| Feed | Velopack's `releases.<channel>.json` per release, signed as above and read through a custom update source that verifies it first. Delta packages come free. |
| Versions | Three-part only: `0.2.1.1507` is rejected, so the build number moves into the version Velopack sees. |
| Not provided | Rollback when a new build fails to start: the fix is the next release, or a fresh download. |
| Unchecked | The GTK/WebKitGTK shell inside an AppImage; updating an ad-hoc signed Mac app. |

## Swap option B: our own helper

`weavie-updater`, built and co-located like the hook relay, keeps today's archives. The exiting app copies
it to `~/.weavie/updates/` and runs it from there. It waits until no process runs from the install
(`/proc/*/exe`, `proc_pidpath`, the Windows process snapshot), swaps, and relaunches at the same path, which
the Linux `.desktop` entry and the Claude `--settings` hook-relay path both bake.

| OS | Swap | Notes |
|---|---|---|
| Linux | `renameat2(RENAME_EXCHANGE)`: one atomic step | Refuse an unwritable parent (e.g. `/opt`). |
| macOS | `renamex_np(RENAME_SWAP)` on the whole `Weavie.app` | Extract with `ditto -x -k`. Refuse a translocated app (`SecTranslocateIsTranslocatedURL`) and ask the user to move it to /Applications. |
| Windows | Two renames, journalled | Before the first rename the helper writes `~/.weavie/updates/swap.json` and an `HKCU\…\RunOnce` entry for itself, so a logout or crash between the renames finishes at next logon. Refuse an install that needs elevation. |

A refusal is shown where the user is, with that build's download link.

The previous build is kept only until the new one starts: the new build writes
`~/.weavie/updates/started-<N>` as soon as its window and page load, before it opens any stored state. An
exit before the marker swaps back, relaunches the old build, and records N as bad; the old build reports
it. Old code never runs on state a newer build has opened, because AGENTS.md promises no backward
compatibility.

## macOS identity

These hold for either option (confirmed with the macOS signing research):

- **App Management** (Ventura+) lets only code signed with the bundle's Team ID modify it. An ad-hoc build
  has no Team ID, so the replace may be prompted or blocked.
- **TCC grants** (folder access) are keyed on the signature. An ad-hoc signature changes every build, so
  macOS asks again after every update; a Developer ID signature is stable.
- **Bundle check**: with Developer ID, the new bundle is checked against the running app's own designated
  requirement (`SecCodeCopySelf` → `SecCodeCopyDesignatedRequirement`) before the swap. A Team ID change
  breaks this check and resets every TCC grant.

## Build order

1. Release pipeline: the channel stamp, the signed feed, and the chosen option's packages.
2. Core: feed read, download and signature check shared with the runner.
3. Core app updater: checker and *Update available*, with a download link where the swap is refused.
4. The swap (option A or B) per OS.
5. Restart through the aggregate gate, reopening every workspace window.

## Open decisions

- **Velopack or our own helper.** Velopack removes the riskiest new code (the three swaps) and adds delta
  downloads and a Windows installer; it changes the Linux package to an AppImage and drops start-failure
  rollback.
- **Signing key custody**: an Actions secret, or a key kept offline that only signs stable.
- **macOS before Developer ID**: ship macOS self-update only with Developer ID, or ship Linux and Windows
  first and give macOS the notice and link until then.
