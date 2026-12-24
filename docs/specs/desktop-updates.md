# Desktop updates

The Windows, Linux and macOS apps update themselves from Weavie's GitHub releases: they look for a newer build,
download it quietly, and swap it in as the app quits. The runner and its workers have
[their own updater](runner-auto-update.md). Local builds, `Weavie.Headless` and browser pages never update.

The code is `src/Weavie.Hosting/Desktop/Updates`, shared by the three apps. `DesktopUpdater` decides,
`DesktopReleaseFeed` finds and downloads, `ReleaseAttestation` verifies, `DesktopInstall` swaps files.

## What the user controls

| Setting (this device) | Values | Meaning |
| --- | --- | --- |
| `updates.mode` | `ask` (default) | Checks at launch and hourly and downloads; installs when told |
| | `always` | The same, and installs at every clean quit |
| | `off` | No request unless the user asks for a check |
| `updates.channel` | `stable`, `latest` | Starts as the channel the package was built for; never changes by itself |
| `updates.ignoreServerVersions` | `false` | Lifts the server hold below |

One icon beside the window buttons, also in the Welcome window, stands for the updater: dim until there is a build to
act on, red when one couldn't be fetched. Its tooltip gives the version and the state. Its card and the
`weavie.desktop.*` commands offer the check, the download, **Restart to Update** and **Install on Next Restart**. That
last choice covers the next quit, follows a newer build that is ready by then, and ends when any of these settings
changes. The card's **Always update when you restart Weavie** switches between `ask` and `always`. The files are
swapped as Weavie quits, so closing it and opening it again is a restart.

**See what's new** opens the release page of the build on offer. Its notes list the pull requests merged since the
previous stable release, for Stable and Latest alike.

A build is never older than the running one. Stable takes the highest promoted `vX.Y.Z` release; Latest takes
`main-latest`.

**Server hold.** Stable doesn't go past the newest build among the servers that have loaded sessions, so a client
isn't newer than every server it talks to. The page reports each server's name and build, and the card names the
servers that have to update first. A server that drops its connection still counts until its sessions are parked, it
is removed, or Weavie quits. A closed window's servers stop counting at the next check, so quitting, which closes them
all, never makes a newer build eligible. A server counts from its first answer, so one that can't be reached since
Weavie started holds nothing back. Neither does one built from source, whose build is 0.

**Restart to Update** first lists what it would end in every window: running or waiting agents, open questions and open
terminals. It unpacks the update before it ends anything, and restarts only into the build, and over the work, that the
user accepted. Work on servers continues.

## Trust

```mermaid
flowchart LR
    plan[release-plan.json] --> attest
    archives[Packaged archives,<br/>notarized macOS ZIP] --> attest[release.yml signs their names<br/>and SHA-256 with the plan]
    attest --> bundle[weavie-attestation.json]
    bundle --> check{Signed by release.yml on main<br/>in this repository?}
    check -->|plan, digest| download[Download matches the digest] --> install[Checked again at install]
```

- GitHub signs with a short-lived Sigstore certificate that names the workflow. There is no Weavie key to keep.
- A valid signature alone doesn't say which file it covers, so the app reads the archive's name and digest from the
  signed statement and compares the bytes itself, after the download and again offline at install.
- The plan's channel and version must match the release that carries it.
- On macOS the new bundle must also satisfy the running app's own signing requirement (bundle ID and team).
- A stable release is a GitHub prerelease until it is promoted, and the app ignores those. That mark isn't signed, so
  someone who can edit Weavie's releases can offer a signed build before it is promoted, but not an altered or older one.
- A connected server, or an agent on it, can hold Stable back, change this device's update settings and ask for a
  restart. It can't make the app install anything the workflow didn't sign.
- On Linux and macOS only the user who owns the app's files can update it, in a folder no other user can open. Other
  users of the same copy get the download page, and don't hold back an install. On Windows the folder is as private as
  the one Weavie is in.
- The check rests on the `Sigstore` package for .NET, a young library with one maintainer.
- Sigstore's public keys come from the storage bucket behind `tuf-repo-cdn.sigstore.dev`. That address accepts only
  TLS 1.3, which .NET doesn't have on macOS or Windows 10. The keys carry their own signatures, checked against a root
  built into the package, so where they come from can't change them. Sigstore documents only that address, so if it
  closed the bucket, every check would fail until a newer build was installed by hand.
- A change to `release.yml` on `main` can sign anything. Whoever can merge there is trusted.

## Installing

An archive for Windows or Linux lists its own top-level names in `weavie-files.txt`. On macOS the one shipped item is the
app bundle. The install runs inside the app as its last act, after every window and session has closed:

1. The archive unpacks into `.weavie-update/new`, beside the app. On macOS that folder is `.Weavie.app-update`, after the
   bundle's name.
2. The shipped names move to `.weavie-update/old`, and the new ones move into their place. If a move fails, everything
   moves back.
3. After Restart to Update, the new copy starts once.
4. The new copy deletes `old` and the installed archive when its first page is up, and reports the result.

Other files in the folder stay. Files the user added *inside* a shipped folder move to `old` with it and are deleted:
unpacking a release by hand over an older one leaves such files too, so they can't stop an update. A file or folder in
the way of a new one that Weavie didn't ship does stop it, and Restart to Update names it before anything closes.

Several Weavie processes can run from one copy on Linux. The last one to quit installs. A process started while the copy
is being replaced waits, then starts itself again from the new files.

A copy can't update itself when its folder is read-only or has no `weavie-files.txt`. The card then says why and opens
the download page. Weavie never asks for administrator rights.

## If the new copy doesn't start

Weavie doesn't roll back by itself. The previous copy stays in `.weavie-update/old`, next to the app, until a new one has
worked. Move its contents back over the app, or unpack a fresh download there. The same applies after a power loss
during the swap.

## Tests

`DesktopUpdateTests` covers the decisions, the swap, and a recorded real GitHub attestation. `e2e/desktop/update.spec.ts`
restarts the published app into a newer build on each OS. Its feed comes from `WEAVIE_FAKE_UPDATES`, which only a build
numbered zero reads.
