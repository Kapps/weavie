# Desktop auto-update

**Status:** proposal — research done, not built. Open decisions are listed at the end.

The desktop apps (Linux, macOS, Windows) have no update path. A client must run the exact build of every
worker it connects to, and a runner with `--auto-update` moves its worker on every few days, so each update
breaks its remote clients until each user downloads the new archive by hand. This spec makes the desktop
app update itself in place, from its channel or to the exact build of the worker it is connected to.

## Why not a notice with a download link

A notice fixes nothing on its own: the user still finds the asset, quits, extracts over the install, and
on macOS clears quarantine, every few days. Everything a notice needs (feed, asset lookup, mismatch
detection) is a prefix of the full design, so the notice is one step of the build, not a separate product.

## Shape

```mermaid
flowchart LR
    subgraph Core [App updater in Core, one per process]
        C[Checker: channel feed + connected worker builds] --> D[Download + verify signed manifest]
        D --> S[Stage under ~/.weavie/updates/N]
        S --> G[Gate over every window's HostCore: quiet, or Restart now]
    end
    G -->|exit| H[weavie-updater, copied out of the install]
    H --> W[Wait until no process runs from the install]
    W --> R[Atomic swap of install and staged]
    R --> L[Launch new build at the same path]
    L -->|writes started marker| OK[Keep]
    L -->|exits before marker| RB[Swap back, relaunch old, mark N bad, report]
```

- **One app updater per process, in Core.** Checking, downloading, verifying, staging and the restart
  gate are the same on every OS ([host core](host-core-unification.md)). macOS and Windows run one
  `HostCore` per window, so the updater is an app-level service the host constructs once; its gate is the
  union of every live core's drain holds (`src/Weavie.Hosting/HostCore.Drain.cs`). The runner-managed worker
  never constructs it, because the runner owns the worker's updates.
- **The swap is one small helper, `weavie-updater`**, built and co-located like the hook relay. The exiting
  app copies it to `~/.weavie/updates/` and runs it from there, so nothing runs from the install folder
  while it is replaced. Old, known-good code performs and watches the swap, the same principle as the
  runner's.
- **The install path never changes.** The Linux `.desktop` entry and the Claude `--settings` hook-relay
  path both bake the executable's location, so the update replaces the install in place rather than adding a
  `versions/<N>/` layout. `VersionStore` stays runner-only.

## The swap

The helper asks the OS which processes run from the install (`/proc/*/exe`, `proc_pidpath`, the Windows
process snapshot) and waits until none do: a second Weavie, a lingering hook relay or `weavie` script call.
On Windows a rename can still fail on a process with its working directory there; a failed swap is reported
on the next launch and the staged build waits for the next quit.

| OS | Swap | Notes |
|---|---|---|
| Linux | `renameat2(RENAME_EXCHANGE)`: one atomic step | Refuse an unwritable parent (e.g. `/opt`). |
| macOS | `renamex_np(RENAME_SWAP)` on the whole `Weavie.app` | Extract with `ditto -x -k`. Refuse a translocated app (`SecTranslocateIsTranslocatedURL`) and ask the user to move it to /Applications. |
| Windows | Two renames, journalled | Before the first rename the helper writes `~/.weavie/updates/swap.json` and an `HKCU\…\RunOnce` entry for itself, so a logout or crash between the renames finishes at next logon; both are removed after. Refuse an install that needs elevation. |

No OS prompts on the new build: a file Weavie downloads itself carries no quarantine flag (macOS) or
Mark-of-the-Web (Windows). A refusal is shown where the user is, with that build's download link.

macOS adds two rules (confirmed with the macOS signing research):

- **App Management** (Ventura+) lets only code signed with the bundle's Team ID modify it. A Developer ID
  `weavie-updater`, signed with its own identifier `io.github.kapps.weavie.updater`, passes; an ad-hoc build
  has no Team ID and may be prompted or blocked.
- **Bundle check**: before swapping, the helper checks the new bundle against the running app's own
  designated requirement (`SecCodeCopySelf` → `SecCodeCopyDesignatedRequirement`, strict, all architectures,
  nested code), never a hardcoded one. A Team ID change breaks this check and resets every TCC grant.

## Rollback

Rollback covers one failure: **the swapped-in build cannot start on this machine** (missing native
library, bad signature, startup crash). The new build writes `~/.weavie/updates/started-<N>` as soon as its
window and page load, before it opens any stored state. The helper deletes any old marker, launches, and
waits for the marker or for the process to exit. An exit before the marker swaps back, relaunches the old
build, and records N in `~/.weavie/updates/bad.json`; the old build reports it. A bad build is skipped by
channel updates and is installed again only when the user picks it.

Old code never runs on state a newer build has opened: AGENTS.md promises no backward compatibility, so
`settings.toml`, `sessions.json` or `acp-conversations.db` written by build N may not load in N−1. A build
that starts and then fails is fixed forward by the next release. The same rule makes downgrades an open
decision below.

## Releases

```mermaid
flowchart TB
    P[release.yml publish] --> T[build-N annotated tag: release plan with channel + version]
    P --> B[latest: immutable prerelease build-N with all assets + updates.json + .sig]
    P --> V[stable: vX.Y.Z with all assets + updates.json + .sig]
    B --> L[main-latest points at the newest latest build]
```

- **Every build is found by number.** The `build-<N>` annotated tag already carries the release plan
  (channel, public version). A latest build lives at the immutable prerelease `build-<N>` (today
  `main-latest` is deleted and recreated, so a superseded latest build's archives are gone); a stable build
  at `vX.Y.Z`. Old latest prereleases are pruned by a retention rule; asking for a pruned build reports
  "build N is no longer published" instead of offering a dead link.
- **One signed manifest per release.** `updates.json` lists `{ build, version, channel, assets: name → sha256 }`,
  signed with an ECDSA P-256 key held as an Actions secret; the public key is compiled into the app and
  the runner. A client verifies the signature, then each asset's digest against the manifest, never against
  the release API's digest. This also closes issue #208's unsigned-bundle finding for the runner. Rotating
  the key ships the new public key one release before the release that signs with it.
- **Builds carry their channel.** The release stamps the channel next to the version, so a client knows
  the channel it came from. Dev builds (`0.1.0.0`) have none and never update.

## Target build

1. **The connected worker's build**: when every live connection reports one build (the hello
   `buildNumber` the mismatch banner compares, `src/web/src/chrome/update-store.ts:144`; dev builds
   excluded) and it is newer than the client's, it is an ordinary update. This turns the mismatch banner
   (`src/web/src/App.tsx:2254`) into an action: *Update to build N*.
2. **The channel's newest build**: otherwise, never lower than the installed build.

Workers on different builds cannot all be matched by one client process; the banner names them and offers
no action. A worker older than the client gets the banner as today, naming the runner as the side to update.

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

Device-owned settings live on the desktop's embedded host, the thing being updated. `off` stops channel
polling but keeps *Update to build N*, since that is user-initiated.

## Build order

1. Release pipeline: `build-<N>` prereleases with retention, signed `updates.json`, the channel stamp.
2. Core: move the feed and download code out of `Weavie.Runner`, add manifest verification, use it in the
   runner too.
3. Core app updater: checker, staging, *Update available / Update to build N* with a download link.
4. `weavie-updater`: per-OS swap, Windows journal, started marker and rollback.
5. Restart through the aggregate gate, reopening every workspace window.

## Open decisions

- **Downgrades** to an older worker's build: refuse (the runner must be updated instead), or offer with a
  warning that the older build may not read this machine's state.
- **Default apply mode**: restart when quiet (keeps clients in step with auto-updating runners) or only on
  the user's restart.
- **Retention** of `build-<N>` prereleases: a count, an age, or "the last N latest builds".
- **Signing key custody**: an Actions secret, or a key kept offline that only signs stable.
- **macOS before Developer ID**: ship macOS self-update only with Developer ID (App Management, stable TCC
  grants, bundle check), or ship Linux and Windows first and give macOS the notice and link until then.
