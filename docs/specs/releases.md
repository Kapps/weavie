# Releases and update channels

Weavie has one public version across the desktop shells, runner, worker, and embedded web app.
`0.2.1.1507` displays public version `0.2.1` and internal build `1507`. Public versions change only
on a manual stable release. The build number is `release.yml`'s run number, shared by both channels;
ordinary CI and local builds use build zero. `Directory.Build.props` declares the initial public
baseline (`0.1.0`). The latest published `vX.Y.Z` release supplies subsequent public versions.

Assembly and file versions use the three-component public version. Informational version and the
web bootstrap include the internal build number. The runner bundle's manifest and managed
`versions/<build>/` layout use the integer build number independently of public version arithmetic.

## Releasing from GitHub

The repository owner opens **Actions → release → Run workflow** on `main`:

| Input | Meaning |
| --- | --- |
| `channel` | `stable` (default) or `latest` |
| `bump` | `patch` (default), `minor`, or `major`; applies only to stable |
| `source` | Published build number or full 40-character commit SHA; blank pins `main`'s current tip, even if its CI has not finished |

For stable `0.2.1`, patch selects `0.2.2`, minor selects `0.3.0`, and major selects `1.0.0`.
Before the first stable release, the same arithmetic applies to the baseline: minor selects `0.2.0`.
Starting the workflow authorizes publication once all packages are complete, the final Mac ZIP
passes signing and notarization checks, and the desktop manifest and its proof are verified.
Release checks remain advisory.

```bash
# Release main's current tip as the next minor version.
gh workflow run release.yml --ref main -f channel=stable -f bump=minor

# Release a specific recorded build's source as the next patch version.
gh workflow run release.yml --ref main -f channel=stable -f bump=patch -f source=1507

# Build a specific main-history commit for the latest channel.
gh workflow run release.yml --ref main -f channel=latest -f source=<full-commit-sha>
```

The source selector chooses **source code**, not an existing binary. A new run builds that exact
commit with its newly allocated build identity and, for stable, the new public version. The source
must belong to `main`'s history. Manual latest builds can explicitly select an earlier source;
automatic latest publication refuses to replace a newer main commit with an older one. Latest publication also checks the published runner manifest and rejects older
or identical build numbers, so retrying a superseded run cannot rewind the feed.

Every publication records an immutable annotated `build-<number>` tag containing its
source commit, public version, build number, and channel. Numbered selection uses that provenance,
not the workflow run's `head_sha`, which identifies only the trusted release scripts. The run summary,
release notes, and `release-plan.json` name the source commit that was built.
Build-number selection is available for builds recorded by this release system. Commit selection
requires source that supports the current release contract.

## Validation and publication

Normal PR/push CI runs web checks, shared .NET tests, Linux native checks, and Linux E2E. Linux also
runs full .NET formatting for every evaluable project, including Windows source, and whitespace
formatting for macOS source. Full macOS semantic formatting runs on stable release validation.
The project list comes from `weavie.slnx`; the platform catalog lives in `.github/platforms.json`.

Automatic latest builds start only after successful push CI for this repository's `main`. They
publish every desktop archive (Linux, macOS, Windows) and the runner bundle to the rolling
`main-latest` GitHub prerelease. PR CI never packages releases.
A manual latest build runs Linux CI against its pinned source before publishing. Manual release
checks are advisory: failures remain visible in the workflow but do not block publication.

Both channels ship a single macOS app in a ZIP. The packaging job checks the complete bundle
and uploads it as `signing-input`, outside the publisher's `weavie-*` artifact selection. A separate
GitHub-hosted Mac uses the `macos-signing` environment restricted to `main`. Only the signing step
receives the Apple credentials. It signs the nested code and app with Developer ID, submits the
archive to Apple and staples the notarization ticket to the app. It extracts the final ZIP and
checks the signatures, ticket and distribution policy before uploading the release artifact.
The publisher compares the ZIP's SHA-256 with the signing job's output before creating any tags.

Stable runs the same checks plus Windows/macOS native checks and E2E. Every source checkout, including
E2E bundle, shards, and report, begins with the trusted workflow revision and full Git history.
The trusted checkout helper requires a full SHA and verifies its ancestry against fetched
`origin/main` before checking out any selected files, with Git hooks disabled. Unmerged PR
commits are rejected independently at each checkout boundary. The write-privileged final job runs
publisher code from the trusted workflow revision, with no credentials persisted in build checkouts.
Setup actions, the platform catalog, formatting helper, and release-script tests also come from
that trusted revision. The formatting helper operates on the source checkout's working directory;
application builds and tests use the selected source. Jobs validating selected release sources never
save shared dependency or browser caches. Ordinary PR CI is a separate trust boundary: repository
fork-workflow approval settings must require owner approval if external PR code must not run
automatically. PR-modifiable workflow checks cannot enforce that repository-level policy.

Desktop packages carry `desktop-release.json` with the channel, public version, build, platform
and selected source from the release plan. The packaging job checks that the selected source
is checked out and that the app includes the exact stamp. On macOS the file is in
`Contents/Resources` before signing. The selected commit must include desktop stamp support.
Ordinary local builds use build zero and are ineligible for desktop updates.

The Windows ZIP and Linux tarball each extract to a single `Weavie/` folder. The folder keeps
the published layout and includes `desktop-files.json`. Its `files` and `directories` arrays list
owned paths relative to the folder using `/`. The file list includes the inventory itself.
Linux tarballs preserve executable modes.

### Desktop manifest and verification

The trusted release job generates `desktop-manifest.json` after downloading the final archives.
It checks each archive's embedded stamp against the release plan and uses the signing job's
digest to identify the final Mac ZIP. The manifest records `channel`, `version`, `build` and
`commit` from the plan. Its `platforms` array contains one entry per desktop RID with
`platform`, `asset`, `size` in bytes and `sha256` of the complete archive.

The same job attests the manifest through a pinned [GitHub provenance action](https://github.com/actions/attest)
and saves its bundle as `desktop-manifest.sigstore.json`. Stable and Latest publish both files
with the desktop and runner archives. Publication requires a verified proof for the staged
manifest and exact archive sizes and digests. The manifest step reports when it has already
verified and reused the pair from a public Stable release.

The desktop verifier pins the GitHub Actions issuer, the Weavie repository ID and the release
workflow on `main`. It requires SLSA v1 provenance, transparency evidence and exactly one
subject named `desktop-manifest.json` with the SHA-256 of the original bytes. It refreshes
trusted Sigstore roots through TUF and can reuse a verified root snapshot offline.

After checks finish and all packages pass, stable publication:

1. Creates annotated `vX.Y.Z` with the exact source and build provenance.
2. Uploads all desktop archives, runner bundles, the release plan, the manifest and its proof
   to a draft GitHub Release. It checks the uploaded asset names, sizes and digests before
   publishing. Retrying a public release checks the same metadata against the staged bytes.
3. Publishes that complete, permanent release with generated release notes.
4. Advances `stable` to the **same annotated tag object** as `vX.Y.Z`.
5. Marks the versioned release as GitHub's latest stable release for easy discovery.

There is no separate mutable `stable` Release with duplicated assets. The `stable` Git ref is a
single atomic pointer to the permanent versioned release. Downloads are the exact packaged
artifacts, never rebuilt during promotion. Users download stable releases from
[GitHub Releases](https://github.com/Kapps/weavie/releases/latest).

Stable plans record the current annotated Stable tag ID in `stablePredecessor`. The desktop
manifest carries a `history` array ordered from oldest to newest. Each entry holds the earlier
version's `tag`, `build` and manifest `sha256`. The release job verifies the promoted predecessor's
manifest with its `desktop-manifest.sigstore.json` bundle before carrying the index forward.
An initial release or a promoted predecessor from before desktop manifests starts with an empty
index. Once the predecessor's plan records desktop history, missing metadata blocks publication.
If public Stable versions already exist, a missing `stable` pointer blocks a new plan.
The Latest manifest has no archive history.

## Failure and concurrency

Stable attempts serialize planning through publication, so simultaneous requests cannot allocate
the same public version. GitHub concurrency retains the active run and one pending successor;
another queued request can replace that pending run. The latest channel has its own concurrency group.

Failed release checks can still create a versioned release and move stable. Failure during preparation,
packaging, signing, notarization, ZIP verification, manifest generation or provenance verification
blocks publication on every platform and leaves the previous release available. Cancelling the
workflow before publication also blocks it.
A failed stable upload cleans its draft and
unpublished version tag, leaving stable intact. A release that was published before stable promotion
failed remains permanent: that public version is consumed. **Re-run failed jobs** to finish its
promotion from the same plan and artifacts, without rebuilding or replacing published assets.
A retry verifies and reuses any already published desktop manifest and bundle. A change to
Stable since planning blocks promotion unless that same version is already the promoted head.

Re-running all jobs is rejected because it would recalculate the version under an existing build
number. Start a new workflow when you intend to rebuild. API/cleanup failures remain visible as
failed workflow steps; they never authorize moving a channel to an incomplete release.

## Desktop updates

For the first updater-enabled release, download and open a fresh copy following the
[desktop download instructions](../../README.md#client). Keep the old copy until the new one opens.
In a workspace, click the build number in the title bar to open **Desktop updates**. The control is
also available on Welcome. To check from the command palette, run **Check for Desktop Updates**.

### Choosing a channel and install mode

Ask your agent to set the device setting `updates.channel` to `Stable` or `Latest`. The change
applies to this desktop immediately. Clear the setting to follow the channel of the installed package.

| Channel | Where updates come from |
| --- | --- |
| Stable | Weavie picks the newest eligible archived release. If you have loaded remote sessions, including idle ones, the newest worker build among them caps the selection. Set `updates.ignoreServerVersions` to `true` to lift that cap. |
| Latest | Weavie follows the rolling `main-latest` prerelease and ignores remote worker builds. |

Switching from Latest to Stable can leave you waiting for a newer eligible Stable build. The
installed build stays in place until the selected channel offers a higher build.

Choose the device setting `updates.mode` to control downloads and installation on either channel.
Ask and Always check on launch and hourly, then download eligible updates in the background.

| Mode | What to do |
| --- | --- |
| Ask (default) | Choose **Restart to Update**, **Install on Next Quit** to apply the newest eligible update ready at the next normal quit, or **Always install on quit** to change the setting. Closing the panel postpones the decision. |
| Always | Weavie installs a ready update when you quit normally. Use **Restart to Update** to apply it sooner. |
| Off | Open **Desktop updates** and choose **Check for Updates**. When an update is available, choose **Download**, then **Install and Restart**. The setting stays Off. |

Installing on a normal quit leaves the app closed. Restarting from the update panel reopens Weavie.

### Updating from a protected location

If Weavie reports a permission problem, the update panel names the location. After permissions are
resolved, use **Retry Install**. You can also quit Weavie and move the whole `Weavie` folder or
`Weavie.app` to a writable location. On macOS, use Finder to move the app out of a mounted or
temporary location before opening it. Open the relocated copy and point any shortcuts at it.

If the copy must stay in a protected location, ask an administrator to replace the whole folder or
app using an official archive, then reopen it under your usual account. **Manual Download** opens
the [official releases page](https://github.com/Kapps/weavie/releases).

### Recovering a desktop installation

Weavie keeps the previous copy until the new build opens a usable workspace or Welcome. If the
new build cannot start, close every Weavie instance using that installation before moving files.

1. If the update error names the backup, use that path. Otherwise, show hidden files and look for
   `install-outcome.json` in a `.weavie-update-<id>` folder beside the installation. Match
   `installName` to the original folder or app name and `plan.stagingId` to `<id>` with the hyphens removed.

   | `backup` in the record | Backup location |
   | --- | --- |
   | `StagedTree` | `Weavie` or `Weavie.app` directly inside `.weavie-update-<id>` |
   | `Sibling` | `.weavie-backup-<id>` beside the original install, with `.app` appended on macOS |
   | `None` | The record identifies no backup. |

2. Check the backup's `desktop-release.json` against `plan.running` in the record, including the old
   build number. On macOS the stamp is under `Contents/Resources` in the backup app. If you cannot
   identify the previous copy, use a fresh [official download](https://github.com/Kapps/weavie/releases).
3. Move any failed copy aside. Move the complete backup back to the original install path,
   or unpack the fresh download there. Ask an administrator for help if that path is protected.
   Open Weavie from its original shortcut. Leave your settings, workspaces, and neighboring files in place.

## Runner channels

```bash
./current/Weavie.Runner --auto-update          # stable
./current/Weavie.Runner --auto-update stable   # stable
./current/Weavie.Runner --auto-update latest   # main-latest
```

Without the flag, updates are off. Unknown channels and duplicate flags fail at startup. The
selected channel is visible on the runner status page. Authentication uses `--github-token` for
private release feeds.

Stable resolves `git/ref/tags/stable`, loads the annotated tag object to obtain `vX.Y.Z`, then reads
that version's release assets and digests. Once resolved, the immutable version pins the download
even if another stable release is promoted concurrently. Latest reads the `main-latest` release.

Switching from latest to stable does not downgrade an installed newer build: the status page
explains that it is waiting for a newer stable build. Installation and worker draining follow
[the runner update lifecycle](runner-auto-update.md).
