# Desktop updates that wait for you

Keep Weavie current on Windows, Linux and Mac without interrupting local or remote work.

## Choices from the interview

| Choice | Why I recommend it |
| --- | --- |
| Download quietly and ask. Offer Always on quit and Off. | Users can restart when ready. An idle keyboard tells us little about running agents or shells. |
| Follow the chosen channel. | Connecting to a preview server should never opt someone into previews. Latest users want updates even when servers lag. |
| Cap Stable at the newest server with loaded sessions. Allow an override. | The oldest server could hold everyone back. Archived releases help close the gap, though servers may still disagree. |
| Replace the portable app as a unit. | One folder keeps libraries, tools and UI together without an installer. [Velopack](https://docs.velopack.io/packaging/operating-systems/linux) would require AppImage on Linux. Existing users download the first capable release once. |
| Use normal quit and startup. | A second restore path would hide everyday startup bugs. Warn about affected work and track those bugs separately. |

## Decisions for approval

| Decision | My recommendation |
| --- | --- |
| Who authorizes updates? | Have [GitHub attest](https://github.com/actions/attest) the release workflow’s list of downloads. This detects a file and checksum replaced together without local signing or another private key. A compromised workflow can still publish harmful code. Keep Apple signing and notarization. |
| How much recovery? | Restore on replacement failure. Keep a backup until the new app opens. Accept manual recovery after a power cut or failed startup to avoid a permanent launcher. |
| Where does it belong? | **B** in the [mockups](requirements.md#5-placement-review). The title bar gives the desktop a predictable place across workspaces and pane changes. The footer keeps the runner action beside its backend. |

Restart may lose unsaved input or reopen only the last workspace. Protected folders
may require administrator permission or a manual download. Test replacement on every platform,
especially whether the Windows updater survives exit.

[Acceptance criteria](requirements.md) · [Implementation checklist](tasks.md)
