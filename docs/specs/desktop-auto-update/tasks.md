# Desktop auto-update checklist

[Design](design.md) · [Acceptance criteria](requirements.md)

Work in order. Check off each task with its test evidence. As you encounter startup or shutdown
risks, add them to the [risk record](requirements.md#9-restoration-risk-record) in the same change.
Use disposable installs and isolated settings. Keep all test signing identities out of shipped code.
The platform tests run on their native hosts. Record which results need CI or a signed release run.

## Package identity and trust

- [x] 01. Stamp desktop packages from the release plan (§§1, 4). Test both channels, a selected source different from the workflow revision and build zero with updates disabled.
  - Release script tests cover both channels on all three catalog targets, a detached source checkout and build zero.
  - Hosting tests and a Linux Native AOT probe verify identity loading and the build-zero guard. Both Linux release tarballs contain their exact stamps. Windows and macOS package items passed MSBuild checks and still need native package runs.
- [x] 02. Give the Windows ZIP and Linux tarball one owned root and inventory (§7). Extract both fixtures beside an unrelated file and check entry points, helpers, assets, Unix modes and neighbor preservation.
  - Both archive fixtures passed extraction, inventory and neighbor checks. The published Native AOT Linux tarball preserved file bytes and modes, launched from a path with spaces, registered that path in its desktop entry and quit cleanly. A native Windows release package still needs verification.
- [x] 03. Generate the desktop manifest from the final archives and platform catalog (§4). Test exact hashes, missing or duplicate platforms, wrong source stamps and substitution of the pre-signing Mac ZIP.
  - Both channels passed manifest tests for exact archive bytes, catalog coverage, source stamps and Mac ZIP substitution. A local run through the release script matched an independent size and SHA-256 check for all three entries. The Mac and Windows archives in that run were fixtures.
- [x] 04. Verify a real provenance bundle with the shared .NET verifier (§4). Run published-binary tests including Native AOT. Reject a valid signature over different bytes, a different subject, wrong identity and untrusted roots.
  - The public release fixture passed 19 focused .NET tests with package identity coverage. Published Linux managed and Native AOT probes accepted the original artifact, rejected the requested mismatches and refreshed the public Sigstore root through TUF. The Native AOT probe also verified the fixture in an isolated network namespace.
- [x] 05. Build Stable history from the verified promoted predecessor (§4). Test bootstrap, an unpromoted public version, a missing predecessor after bootstrap and a retry with an already promoted head.
  - The release tests cover bootstrap from an empty channel and a legacy predecessor, unpromoted public versions, missing metadata after bootstrap and byte-for-byte reuse on retry before or after promotion. The GitHub asset ID download was checked against a public fixture.
- [x] 06. Attach the manifest and keyless proof in the trusted publication job (§4). Test both asset lists, signing and attestation failure, retry against immutable bytes, no rewind and unchanged runner publication without releasing anything.
  - The release tests cover both complete asset lists, original runner bundle names, signing and proof failures before publication, uploaded Stable byte checks, immutable retries and stale-build rejection. The eight rolling publisher scenarios passed with fake GitHub endpoints. Actionlint validated the workflow. No release was created.

## Selection and downloads

- [x] 07. Implement the pure channel and build selector (§3). Turn every example into a table test, including numeric boundaries, channel switches and no downgrade.
  - All 23 selector cases passed, covering the §3 examples, reassessment after a new observation, channel isolation and numeric boundaries. The focused hosting run passed 42 tests including package identity and provenance.
- [x] 08. Resolve the Stable pointer, verified archive index and rolling Latest assets (§4). Test a moving release, missing proof, wrong platform and a valid historical selection against an isolated feed.
  - Eleven isolated feed cases covered Stable archive selection, both ways Latest can move during a check, and rejection of missing proof, wrong platform, invalid history, identity and digest mismatches. The focused run passed 53 tests including real Sigstore bundle verification.
- [x] 09. Register the three device settings and one process-wide desktop coordinator (§1). Test default inheritance, live changes across two windows and no desktop updater in browser, worker or development hosts.
  - All 91 focused Hosting tests passed. Coverage includes both packaged defaults, explicit channel persistence, live changes across two workspace windows, rejection of relayed writes and build-zero exclusion. A Linux Native AOT package opened and quit cleanly. A build-104 headless executable excluded the three settings in both browser and worker modes over real WebSockets with a release stamp present. Windows and macOS still need native runs.
- [x] 10. Aggregate connected worker builds and loaded session membership across windows (§3). Test startup catalogs, duplicate connections, idle versus parked, disconnect, reconnect, explicit unload and fresh launch.
  - All 135 focused Hosting tests and 40 web tests passed. The tests cover first catalogs, duplicate windows, idle and waiting sessions, parked sessions, build zero, disconnect retention, stale hello rejection, unload, removal and a fresh process. The rebuilt web bundle and Linux Native AOT package passed, and the package opened an isolated workspace and quit cleanly.
- [x] 11. Schedule checks and reconsider eligibility on events (§§2–3). With a fake clock prove one launch check, hourly checks, manual results, immediate release of a hold and zero automatic requests while Off.
  - All 109 focused Hosting tests passed. Fake-clock coverage includes startup and hourly checks, coalescing, manual outcomes, release of a hold on reconnect, Off, channel supersession and cancellation on quit. The Linux Native AOT package opened an isolated workspace with updates Off, quit cleanly and created no trust cache.
- [x] 12. Download and verify the selected archive into private storage (§§2, 4). Test interrupted transfers, changed bytes, setting changes in flight, supersession and revalidation of a cached build.
  - All 122 focused Hosting tests passed. Isolated transfers covered interruption and cancellation, size and digest mismatches, cross-launch cache revalidation, historical Stable selection, a moving Latest release, and policy changes that supersede an active transfer. The Linux Native AOT app opened and quit with updates Off and created no archive cache.
- [x] 13. Prepare a complete replacement safely (§7). Exercise path traversal, escaping links, name collisions, incomplete trees, user additions, disk exhaustion and a changed install between preparation and use.
  - All 152 focused Hosting tests and 8 Core file-reading regression tests passed. A Linux Native AOT probe prepared and revalidated an archive from the packaging script beside an unchanged neighbor. Native Windows permission checks and a signed Mac archive run are covered by the later platform tasks.
- [x] 14. Implement consent and the final eligibility check (§§2–3). Test dismissal, a newer staged build on next quit, one-time expiry, Always, explicit Off installation and revocation after a policy change.
  - All 164 focused Hosting tests passed. Coverage includes consent expiry, an incomplete newer download, a falling Stable ceiling, replacement of a rolling Latest offer, and stale restart confirmation. A Linux Native AOT probe selected build 108 after consent was armed at build 106 and consumed the one-time choice.

## User decisions and shutdown

- [x] 15. Review A and B with the user at the UI step (§5). Show simultaneous desktop and runner updates plus the no-pane case, then record the chosen placement and how it works at narrow widths.
  - Recorded B in §5 after showing both mockups. The browser checked both prototypes at 868, 390 and 320 CSS px. All 23 focused regressions passed across title-bar, Welcome, shell-footer and runner update behavior.
- [x] 16. Expose desktop status and commands through the local bridge and registry (§§1, 5). Test palette and agent routing from a remote tab and verify the runner action still reaches its original target.
  - Passed 167 focused Hosting tests, 159 Core tests, 67 web unit tests and the Chromium routing test. The browser test exercised the palette and agent on an Atlas tab, rejected a direct remote view invocation, ignored supplied download target arguments and confirmed the runner restart reached Atlas. The Linux Native AOT app opened Welcome and a workspace with updates Off and quit cleanly.
- [x] 17. Implement the chosen update controls (§§2, 5). Test manual check → download → install while Off, Ask and Always actions, waiting and error states, simultaneous updates, keyboard hints, Escape and focus return.
  - Passed 62 Hosting tests, 85 Core tests, 75 web unit tests and 16 browser tests. The browser tests covered the Off flow through confirmed restart, Ask and Always, recovery, the separate runner control and keyboard behavior. The Linux Native AOT app opened Welcome and a workspace with updates Off.
- [x] 18. Collect restart risks across all windows and confirm interruptions (§6). Test a busy second window, waiting task, unanswered prompt, idle terminal, changed risk list, missing window response and cancellation with remote work continuing.
  - Passed 80 Hosting tests, 65 Core tests, 29 web unit tests and 17 Chromium tests. The Hosting run unset the invoking agent's `CODEX_CONFIG` so the fake ACP agent used its own model catalog. The Linux Native AOT build opened Welcome and a workspace with updates Off.
- [x] 19. Tie installation to app-level quit (§6). Test a veto, return to Welcome, crash, pending disposal and a clean exit. Verify teardown cannot lift the server ceiling and only explicit restart requests relaunch.
  - Passed 172 Hosting tests, 56 Linux tests and 18 Chromium tests. The Windows build and macOS managed compile passed. The stamped Linux Native AOT build returned to Welcome and reopened the workspace in the same process, then quit cleanly. An isolated forced exit left no Weavie window.

## Replacement and recovery

- [x] 20. Build the transient helper handoff and install lock (§§6–7). Test parent exit before consent, concurrent processes, independent installations, altered inputs and refusal to act on an arbitrary destination.
  - Passed 157 desktop-focused Hosting tests. The published Linux Native AOT helper passed clean quit, exit before consent, staged-file mutation and arbitrary destination refusal checks. The launcher in the clean quit check reaped the desktop only after the helper finished.
- [x] 21. Implement same-filesystem replacement, backup and outcome recording (§7). Inject failure at each move, verify restoration and test preservation of the backup when recovery itself fails.
  - Passed 166 desktop-focused Hosting tests, including failure at each move, interrupted replacement and a blocked restore. The published Linux Native AOT helper exchanged complete trees, kept the previous build, recorded deferral and validation failure, and refused to act without consent or on an arbitrary destination.
- [x] 22. Connect the Windows helper to actual process exit (§§6–7). Prove the helper survives, ordinary children die, locked files leave a usable app and the original shortcut starts the updated executable.
  - Passed 166 desktop-focused Hosting tests, 24 packaging and publication fixture tests, and five cases in a Windows VM. The Native AOT helper survived the quit harness, ordinary children exited, and both installed-file and staged-file locks left a usable previous build. The unchanged shortcut opened the self-contained ReadyToRun build 106, and Windows UI Automation found Open Folder in Welcome.
- [x] 23. Connect Linux shutdown and replacement (§§6–7). Run the extracted tarball, update it, and launch through its desktop entry. Check executable bits, helper paths and a read-only location.
  - Passed 168 desktop-focused Hosting tests, 56 Linux host tests and 69 release-script tests. Extracted Native AOT Linux builds 104 and 106 exercised both quit paths with an isolated feed. The original desktop entry opened build 106, helper modes and neighbors were preserved, and a read-only parent left build 104 usable.
- [x] 24. Connect Mac termination and bundle replacement (§§4, 6–7). Test deferred disposal, foreign team or bundle, tampered signature, mounted or translocated copy and validation of the final signed archive on macOS.
  - Passed 168 desktop-focused Hosting tests, 71 release-script tests and the Linux Native AOT helper regression. [Native macOS CI](https://github.com/Kapps/weavie/actions/runs/50568454264/job/156034629094) passed the Native AOT build, deferred AppKit disposal, signed and notarized v0.5.1 ZIP extraction and validation, foreign identity and tamper rejection, and refusal on a read-only disk image. Task 27 covers installation between signed updater-era builds.
- [x] 25. Offer explicit elevation on supported targets and manual recovery everywhere (§7). Test refusal, unavailable elevation, input substitution, protected destination checks and relaunch as the original user.
  - The shipped packages have no trusted elevation broker. Protected installs provide manual recovery. Passed 169 focused Hosting tests, 56 Linux tests and six browser tests. A Windows guest refused a protected root even with writable sibling paths. An extracted Linux Native AOT package preserved a protected install, opened the official release page and relaunched from a writable install as the original user.
- [x] 26. Acknowledge the new build at usable startup and report outcomes (§§2, 7). Test Welcome and workspace launches, early failure with backup retained, one success notice, cleanup ownership and no reopen after ordinary quit.
  - Passed 176 focused Hosting tests, 56 Linux tests and 10 Chromium tests. Native AOT Linux packages proved ordinary quit stayed closed, both usable startup screens reported build 106 once, cleanup preserved neighboring files, and a launch that failed before rendering kept the build 104 backup. Windows and macOS compile checks passed.

## End-to-end proof and follow-up

- [x] 27. Add focused UI journeys and the packaged update matrix (§8). Exercise two successive builds per target, both quit paths, consent cancellation, Off, server advancement and runner isolation. Record native results and separate any pending signed-release checks.
  - Passed 176 focused Hosting tests, 15 Chromium journeys and 16 packaging tests. Extracted Linux Native AOT and Windows ReadyToRun builds 104 → 106 passed both quit paths with local fixtures. [Windows CI](https://github.com/Kapps/weavie/actions/runs/50595034912/job/156117143835) drove the packaged app through both cases. The [matrix](requirements.md#packaged-update-matrix) records the native macOS component evidence and the pending signed-release pair separately.
- [ ] 28. Update existing download and release guidance (§§4, 7). Walk through first manual adoption, channel switching, protected locations and recovery from the retained backup using a disposable installation.
- [ ] 29. Reconcile the restoration record against normal quit and update restart (§9). At development end, create a separate Weavie session for the user in this repository with the evidence and spec revision. Verify its identity, share its reference with the user and leave ordinary restoration fixes to that session.
