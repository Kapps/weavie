# Desktop auto-update acceptance criteria

[Design](design.md) · [Checklist](tasks.md) · [Placement review](#5-placement-review)

## 1. Ownership and settings

One desktop process checks, stages and schedules updates for all its windows, including the
welcome window. Keep policy in shared .NET hosting alongside `HostServices`. Workspace cores
supply facts. Native hosts own quit, filesystem and permission operations. Use source-generated
contracts and verify Native AOT builds. Extend the two ends of the bridge together.

- Support the three releases in the [platform catalog](../../../.github/platforms.json).
  Exclude development builds (build zero), browser, headless, runner and worker processes.
  Those processes neither offer desktop actions nor start desktop checks. Leave the runner's
  own updater, browser reload, commands and protocol unchanged.
- Register settings on the device showing the desktop. Use one live value per user across windows.
  A remote session, repository setting or incoming remote command cannot change the local install
  target. Route desktop actions explicitly to the local desktop even with a remote tab focused.
- Proposed registry keys and defaults follow. A fresh installation inherits its packaged channel.
  An explicit choice survives subsequent launches and installs.

| Setting | Values | Default |
| --- | --- | --- |
| `updates.mode` | Ask, Always, Off | Ask |
| `updates.channel` | Stable, Latest | Packaged channel |
| `updates.ignoreServerVersions` | true, false | false |

## 2. Check, download and consent

| Mode | Check and download | Install |
| --- | --- | --- |
| Ask | Check on launch and hourly. Silently fetch the newest eligible update. | Offer **Restart to Update**, **Install on Next Quit** and **Always install on quit**. Dismissing leaves it ready. Ordinary quit alone gives no consent. |
| Always | Same as Ask. | Apply a ready update on normal quit. Still offer an explicit restart. |
| Off | No scheduled checks, trust refreshes, background fetches or automatic installs. **Check for Updates** reports one result. **Download** is separate. | Require explicit installation of the selected verified update. Remain Off. |

- When enabled, run one check at startup even with multiple windows. Coalesce triggers and use
  an injectable clock. A manual check works in every mode. Show up to date, waiting, available,
  downloading, ready, scheduled, or a useful failure with retry and a manual release link.
  A discovery failure must never read as “up to date”. Keep successful automatic checks quiet.
- **Install on Next Quit** authorizes one normal quit for the newest eligible, fully verified
  build ready then. If 106 is ready and 108 finishes in time, install 108. If 108 is incomplete,
  106 remains usable while eligible. Never wait for a network request at exit. Consume the choice
  on actual quit even if nothing qualifies. A cancelled quit leaves it armed. **Always** persists
  across launches. Neither choice triggers a restart on idle.
- Disable automatic work immediately on Off. Cancel background transfers and revoke pending
  automatic and one-time approvals. A cached download grants no permission. Leaving Always for
  Ask stops automatic installation. Switching channel cancels old offers, downloads and one-time
  consent. Discard late results from superseded checks. Explicit restart consent covers only the
  displayed target. If it changes before confirmation, ask again.
- Reuse a verified staged copy across launches only after applying the current policy and checking
  its integrity again. A stale or incomplete download cannot displace a working installation.
  After success, report the new desktop build once on the next usable launch.

## 3. Which build qualifies

Compare the integer release build shared across channels, the fourth part of the displayed
version. Only move forward. Show why a switch from Latest to Stable may require waiting.
Treat the channel as an explicit input even if two builds share a public version.

1. **Latest** uses the current `main-latest` release. Ignore server versions. Keep no Latest
   archive index. **Stable** considers the current promoted Stable release and earlier promoted
   Stable versions. Neither channel crosses over automatically.
2. For Stable, union loaded remote sessions across windows by backend identity. Use the actual
   worker build from the connection hello. Count idle, busy and waiting sessions equally.
   Exclude parked or unloaded sessions, local work, configured servers without loaded sessions
   and the runner supervisor's version. Focus is irrelevant.
3. Take the **maximum** qualifying worker build as the ceiling. Choose the highest eligible
   Stable build above the installed one and at or below that ceiling. Exact matches are optional.
   A loaded development worker contributes build zero. With no qualifying servers or with the
   override on, remove the ceiling. Preserve the existing mismatch warning. This policy cannot
   guarantee compatibility with every server.
4. On disconnect, retain the last qualifying observation for this process. Replace it with fresh
   connection and session facts on reconnect. Remove it after confirmed unload, parking of the
   last session, explicit removal or closure of the last contributing window. Clear it at process
   exit. At startup, use the initial session catalogs of connected backends before committing a
   selection. Never wait for every configured server to connect.
5. Reconsider promptly on server build, connection, loaded membership, channel or setting changes.
   In enabled modes use the verified catalog or refresh it as needed. In Off only re-evaluate an
   explicit choice locally. Recheck eligibility before downloading and at install. Withhold a
   now-ineligible build. Freeze the last aggregate before quit tears down windows and connections.

| Desktop | Channel | Loaded servers | Available builds | Expected outcome |
| --- | --- | --- | --- | --- |
| 104 | Stable | 104, plus parked 110 | 106 | Wait. When 104 reconnects at 106, fetch 106 without waiting an hour. |
| 104 | Stable | 106 and idle 108 | 107 only | 107, even though neither server runs it |
| 104 | Stable | 106 and 108 | 106, 108, 110 | 108 from the archive |
| 104 | Stable | 104 disconnected | 110 | Hold this run. With no connection next launch, allow 110. |
| 104 | Stable | 104, override on | 110 | 110 |
| 104 | Latest | 104 | 110 | 110, subject to mode |
| 110 | Switched to Stable | None | 108 | Wait for a higher Stable build |
| 104 | Stable | Only 104 by quit | 110 already staged | Keep 104. Window teardown cannot lift the hold. |

## 4. Release and trust contract

Follow the [release model](../releases.md). Keep existing check policy and runner assets intact.
The following publication and verification rules are proposed for approval with the design.

- Stamp each package with channel, public version, numeric build, platform and planned source
  commit. Derive these from the release plan. A manual run can select different source from
  the revision running the release workflow. Keep the privileged publisher on trusted workflow
  code. Do not execute downloaded build scripts there.
- Finish all archives first. Preserve signing of nested Mac executables, Developer ID signing,
  notarization, stapling and final extracted ZIP validation. Compare the final ZIP digest with
  the signing job output. A missing package, signing failure, digest mismatch or failed attestation
  prevents publication on **all** platforms.
- Produce one desktop manifest per release with that identity and exactly one entry per supported
  platform giving archive name, size and final SHA-256. Attest the manifest as the explicit
  subject of [GitHub's provenance action](https://github.com/actions/attest). Attach those
  exact bytes and its Sigstore bundle to the same release. Pin the action revision and confine
  added permissions to trusted CI. No local signing, new private signing secret, client token or
  installed command-line tool is required.
- Resolve Stable through its annotated pointer to an immutable version. Include the previous
  promoted head and its authenticated history in the new manifest, with build, version tag and
  manifest digest for each earlier eligible release. Start the history at the first capable
  release. Verify the chosen archive's manifest against that index and its own proof. Never
  select a draft, staging release, unpromoted public version or pre-updater package. An invalid
  history after bootstrap fails visibly. Only the first updater-capable Stable release can
  have an empty history.
- Check the full asset set on initial publish and retry. Reuse and verify an already published
  version's original bytes on retry. Never rewrite it, duplicate a history entry or rewind the
  channel. Pin the release and asset identities for a check. If Latest moves mid-transfer, reject
  mixed results and discover afresh. Never assemble downloads from different releases.
- Use a maintained verifier such as [Sigstore for .NET](https://github.com/mitchdenny/sigstore-dotnet)
  with authenticated, refreshable [trusted roots](https://docs.github.com/en/actions/how-tos/secure-your-work/use-artifact-attestations/verify-attestations-offline).
  Verify the bundle, transparency evidence, GitHub Actions issuer, expected repository identity,
  release workflow on main and SLSA provenance type. Require the verified statement's subject
  name and digest to match the actual manifest bytes. Then check the requested channel, release,
  platform, build, planned source and actual downloaded size and digest. Reject ambiguous entries.
- Repeat integrity and identity checks against the bytes used for installation, using locally
  available verification material on quit. Verify the Mac bundle identity, expected team,
  signature and notarization before replacement. If trust cannot be established, show the reason
  and leave the app intact. Never offer a verification bypass. A manual link opens the official
  download page only. Control of the trusted workflow remains a residual risk.

## 5. Placement review

![A combines two updates in the session footer. B opens the desktop update from the title bar and keeps the Atlas runner update in the footer.](placement.png)

![The narrow layouts show both updates ready, a workspace with no active pane, and the Welcome window.](placement-compact.png)

The sketches show desktop 104 with Stable 106 ready and a separate update for the Atlas runner.
Use **B, separate controls**.

| Surface | Placement and behavior |
| --- | --- |
| Workspace | Put the desktop update control in the title bar's build slot. Keep the runner update in the shell footer for its backend. With both ready, the title bar names the desktop update and the footer names the runner. |
| Workspace with no active pane | Keep the desktop control in the same title-bar slot. It opens the same desktop panel without a session or shell footer. |
| Welcome | Use the trailing edge of the app-drawn title bar. Where the OS draws the title bar, place the same control at the upper trailing edge of the Welcome page. |
| Narrow window | Compact the desktop button to the update icon when the label would crowd the search or native window controls. Preserve the button's full accessible name, tooltip, focus and activation. Fit the panel inside the window and stack the actions when they cannot fit on one row. Keep all build and channel details in the panel. |

- Keep desktop status consistent in every window. Show current and target build, channel,
  the next action and whether installation on quit is once or persistent. Explain a server hold
  with the limiting build and where to change the preference. Closing the panel only postpones.
- Always name the target when both updates are ready. Switching panes cannot retarget an open
  confirmation. The existing runner action and its holds keep their behavior. A desktop restart
  must never send `weavie.update.restartNow` to a server.
- Register user actions as commands for the palette, user bindings and agents. No new default
  shortcuts. Display effective bindings wherever available. Support keyboard navigation, Escape,
  focus return and accessible status text. Keep manual checks discoverable even with no update.

## 6. Restart and quit

1. **Restart to Update** checks readiness and permissions before disrupting work. Collect
   affected local work from every live window. List workspace, session and reason for agents
   working, awaiting input or waiting on tasks, including scheduled work. Warn about **all**
   open local terminals, including apparently idle shells. Identify known foreground jobs.
   Avoid exposing draft contents. Explain that unsaved edits and pending input, including
   local drafts for remote sessions, may be lost and only the last workspace may reopen.
2. Let the user cancel or confirm when work is at risk. Refresh the list if new risks appear
   before committing. A missing window response cannot count as an empty list. A cancelled
   confirmation leaves work and the ready update intact. Disconnect remote views through normal
   shutdown. Never drain, stop or restart a remote worker for a desktop install.
3. Use ordinary app quit, preserving every existing close veto and disposal step. A window
   close that returns to Welcome, hide, workspace switch, web reload, cancelled quit or crash
   cannot commit an install. Ordinary quit with consent applies the update without reopening.
   A confirmed restart launches the normal entry point once, as the original user.
4. Snapshot the decision before teardown. Allow the external helper to commit only on a clean
   handoff and after the old process exits. Prove that the Windows helper survives the host's
   kill-on-close job while ordinary children still die. Do not disable orphan protection.
   Serialize by physical installation. If another instance still owns it, defer visibly without
   killing that instance or letting two writers race. Independent installations stay independent.

## 7. Portable installation and recovery

| Package | Required result |
| --- | --- |
| Windows x64 ZIP | One dedicated `Weavie/` tree, with the executable, runtime, DLLs, UI and helpers. Test paths with spaces and locked files. |
| Linux x64 tarball | One dedicated `Weavie/` tree. Preserve executable bits, native libraries, UI, helpers and the desktop entry's target. No AppImage requirement. |
| Mac arm64 ZIP | Replace the complete signed `Weavie.app` in place. Keep all executable components inside the signing process. On a mounted or translocated copy, explain how to move it to a writable location. |

- Extract and run anywhere suitable. Keep the same launch path, shortcuts, hooks, settings and
  user data. No required installer, resident launcher, service, migration of old flat extractions,
  executable-only swap or mixing of old and new files. Document the first manual download.
- Prove ownership of the running root and contents using package metadata and an owned-file
  inventory or the sealed Mac bundle. Windows and Linux ship a [path inventory](../releases.md#validation-and-publication)
  that includes empty directories. Confine checks to that install and private staging.
  Reject unexpected user files, ambiguous roots, unsafe links or traversal. Leave the entire
  original tree, neighboring files and any unrelated backups alone. Never treat the directory
  containing an arbitrary executable as disposable.
- Fetch to private storage. Isolate partial downloads and validate before extraction. Reject
  absolute paths, escaping links, collisions, unexpected roots and wrong package identities.
  Check free space, access and complete contents. Keep the replacement on the destination
  filesystem. Protect the prepared bytes from modification through the swap.
- When required and supported, offer an explicit administrator action naming the destination
  and an official manual download. Never elevate silently on quit. Limit elevated work to the
  trusted installation operation, independently verify inputs in protected staging and derive
  the destination from the validated installation. Never elevate the desktop, execute code from
  a user-writable staging path as administrator or accept arbitrary paths from the UI. If safe
  elevation is unavailable or denied, preserve the install and show manual steps.
- Use a transient helper outside the tree being replaced. Prefer a platform atomic exchange
  where available. Otherwise move the old tree to an owned sibling backup, then move the new
  tree into its place. Restore on a failed swap. Never run a partial tree. Report failures
  immediately or on next launch if the desktop has exited, with a retry or recovery path.
- Retain the last good copy until the **new build** renders a usable workspace or Welcome.
  Process creation alone is insufficient. Clean up only identified updater-owned files.
  If the app cannot start, a swap is interrupted by power loss or restoration itself fails,
  preserve the identifiable backup. Document how to close Weavie, move aside the failed copy,
  restore the backup to the original path or unpack a fresh official download. Automatic
  crash-loop rollback and a separate boot manager are outside scope.

## 8. Evidence before release

| Layer | Required proof |
| --- | --- |
| Policy and UI | Deterministic clock, per-window and reconnect tests for §§1–3. Exercise simultaneous updates, keyboard paths, cancellation and Off in §5. Cover remote command routing and no desktop UI on the web. |
| Publisher and verification | Exercise both channels, first publication, retry after partial promotion, missing Mac output and a moving Latest release. Accept genuine provenance in published binaries. Reject changed manifest or archive bytes, wrong subject, issuer, repository, workflow, channel, build or platform and unavailable trust. Use fixtures and isolated feeds. No shipping test bypass. |
| Native installation | In disposable installs on **each** shipped target, run packaged old and new apps through explicit restart and quit-only installation. Exercise failure before and during replacement, denied elevation, unrelated files, backup retention and successful cleanup. Verify the helper lifetime and original-user relaunch. Use real Mac signing evidence for the final Mac release check. |
| Regression | Verify ordinary startup, protected local work in a second window, remote work continuing, blocked and cancelled quits, two processes, first launch to Welcome, normal runner restart and the desktop shortcut after update. Record target, build and observed outcome. A simulated filesystem alone cannot demonstrate native replacement. |

### Packaged update matrix

Run each quit path from a fresh extraction of the older build and a fresh user profile. Keep the original
shortcut, an unrelated sibling file and the desktop entry point in place throughout.

| Journey | Pass criteria |
| --- | --- |
| Off, cancel, then restart | Check finds the target while the archive cache stays empty. Download separately. Cancel the restart review and confirm the same process, usable window and original build remain. Confirm a new restart review. The original process exits cleanly and the same entry point opens the target once as the original user. Off persists. |
| Ask and ordinary quit | Wait for the ready update and confirm **Install on Next Quit**. Quit normally. The target and complete old backup exist while the app stays closed. Open the original shortcut. The usable target reports its build once, removes the owned backup and leaves the shortcut and neighbor intact. |
| Failure and isolation | Keep the exact old tree after a blocked or restored swap. Preserve the old backup after failed startup. Advance a loaded Stable worker and see the desktop hold lift. Keep runner status, commands and remote work with their own backend. |

The Windows and Linux development runs use portable builds with a local test release source in the
baseline only. Build the target from the unmodified source using the platform's release publish and
[packaging script](../../../.github/scripts/package_desktop.py). In a separate, disposable baseline
checkout, copy [the fixture source](../../../tests/native/DesktopPairReleaseSource.cs) and
[fixture evidence helper](../../../tests/native/DesktopFixtureEvidence.cs) into
`src/Weavie.Hosting/Desktop`, substitute its constructor for the release source in
`HostServices.CreateProcessSettings`, then publish and package the older stamped build. Keep this
checkout and its baseline archive out of release jobs.

On Windows, use [the pair builder](../../../tests/native/build-windows-desktop-pair.ps1) with a fresh
`-OutputDirectory` after building the web assets at the committed source revision. It builds both
archives in a separate source copy and runs [the native pair test](../../../tests/native/windows-desktop-pair.ps1).
To rerun the driver with existing fixtures, pass the two ZIPs as `-BaselineZip` and `-TargetZip`. Run it in
an interactive Windows PowerShell session with WebView2, or dispatch ordinary CI with
`windows_desktop_pair` enabled. On Linux,
extract the baseline twice. For each profile, put the target tarball in `desktop-pair/` under the
isolated Weavie root and write `offer.txt` alongside it with six lines in order. Use the archive
filename, public version, build number, source commit, size in bytes and lowercase SHA-256. Drive the
two journeys through the app. Switch the isolated Ask profile to Off after the clean quit and before
opening the target to keep the unmodified target offline.

| Target | Development evidence |
| --- | --- |
| Linux x64 | Native AOT build 104 → 106 passed both quit paths, Off check and download, cancellation with the same live workspace, original-entry launch and owned backup cleanup. A separate no-display launch retained the old executable and its pending receipt. |
| Windows x64 | [Ordinary Windows CI](https://github.com/Kapps/weavie/actions/runs/50595034912/job/156117143835) passed portable build 104 → 106 through the actual app controls. Off check and download, cancellation, original-user restart, ordinary quit without reopening, the unchanged shortcut and owned backup cleanup passed. Tasks 22 and 25 also proved helper lifetime, locked-file recovery and protected-root refusal. |
| macOS arm64 | [Native task 24](https://github.com/Kapps/weavie/actions/runs/50568454264/job/156034629094) passed AppKit disposal, final signed archive validation, wrong identity and tamper rejection, and refusal on a read-only image. The signed package pair remains a separate release check. |

### Pending signed-release checks

When two updater-capable artifacts exist, repeat the two journeys with the exact published archives
and the actual verified feed. Record the source and target build stamps, manifest digests and
outcome. For macOS, use a disposable user on real macOS and both final Developer ID signed,
notarized and stapled archives from the same team. Preserve each signed bundle during extraction
and launch it through Finder. Check successful bundle replacement in place, original-user relaunch
and retention of the previous bundle through an early startup failure. A retained, authenticated
Latest archive can serve as the older build when the first Stable release has no updater-capable
predecessor. Select Stable explicitly on that baseline. The legacy signed archive used in task 24
predates the updater release stamp.

## 9. Restoration risk record

Keep this table current during development. Add newly observed startup and shutdown risks with
target, reproduction, evidence and status as they arise. Fix updater regressions here. Keep
ordinary restoration fixes in a separate session.

The Linux comparison used extracted Native AOT builds 104 and 106 with the same profile setup in
each run. Two workspaces were open in separate processes. The first was closed before quitting
the second so the updater could take the installation lock. **Exit Weavie** and the original
desktop entry reopened build 104. **Install and Restart** at the same path reopened build 106.
The original entry and both entries in recents were preserved.

| Risk | Evidence and reproduction | Status |
| --- | --- | --- |
| Fewer workspaces reopen | Both Linux launches reopened only the second workspace. [Initial workspace selection](../../../src/Weavie.Hosting/InitialWorkspace.cs#L13) reads one path. | Reproduced on Linux. Compare quitting with two windows in one app process on Windows and macOS. |
| Unsent replies, attachments or remote-session drafts disappear | The [inline reply test](../../../src/web/e2e/functional/inline-replies.spec.ts#L372) preserved an unsent reply across browser reload. [Draft storage](../../../src/web/src/messaging/session-drafts.ts#L11) uses page memory and `sessionStorage`. | Full-process restart still needs a comparison with unsent text and an attachment in a remote session. |
| Dirty files or scratch buffers disappear | Both Linux launches reopened `Untitled-1` with its typed text. Focused [scratch](../../../src/web/e2e/functional/editing.spec.ts#L59) and [stuck-save](../../../src/web/e2e/functional/session-reload.spec.ts#L38) tests passed for tab closure and session or page reload. | Scratch restored in the Linux comparison. Verify a dirty named file with a failed save on both quit paths. |
| Local terminal jobs stop on quit and can look idle on Windows | A foreground `sleep` stopped on both Linux quits. The updater identified the terminal and its job. Cancelling left the job and window running. Both launches restored scrollback. [Windows ConPTY](../../../src/Weavie.Core/Terminal/WindowsConPtyTerminal.cs#L35) provides no foreground job signal. | Warn for every open terminal. Verify the warning with a long command in a second Windows window. |
| Pending work or shutdown messages are lost | The [restart review tests](../../../tests/Weavie.Hosting.Tests/DesktopUpdateDownloadTests.Restart.cs#L14) cover a busy second window, a waiting task, input requests, changing risks and a missing window response. The [Mac quit path](../../../src/Weavie.Mac/AppDelegate.cs#L110) waits for closing cores. | Review coverage passed. The fate of a pending prompt or background result across a clean app quit needs native verification. |
| Linux can send queued messages after the web view closes | Both Linux quits logged `WEBKIT_IS_WEB_VIEW(webView)` while [queued outbound messages](../../../src/Weavie.Linux/Hosting/HostBridge.cs#L73) drained. Both exited cleanly and reopened successfully. | Reproduced with and without an update. Identify which messages, if any, need to be delivered before the view is destroyed. |

At the end of development create a separate Weavie session in this repository to work through
the record with the user. Give it the evidence and the spec revision, ask it to start by
discussing the risks, and report the session reference to the user in the workflow. Keep
private session identifiers out of the repository. Do not implement a second restore path
in the updater.
