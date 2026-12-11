# macOS signing and notarization

Status: design, not implemented.

The release `weavie-osx-arm64.zip` holds a Developer-ID-signed, hardened-runtime, notarized and stapled `Weavie.app`.
A downloaded copy opens with no Gatekeeper warning. Since macOS 15, an unsigned app opens only through
System Settings → Privacy & Security → Open Anyway; right-click → Open no longer works.

## Accounts and credentials

| Item | Owner | Notes |
| --- | --- | --- |
| Apple Developer Program membership | Repository owner | 99 USD/year. Individual or organization; the Team ID it creates must never change. |
| Developer ID Application certificate | Account Holder | A CI-only certificate, one of the five a team may hold, revocable on its own. |
| App Store Connect **team** API key | App Store Connect Admin | Developer role. Individual keys cannot use `notarytool`. |

Apps signed while the certificate was valid keep running after it expires; only revocation stops installed copies.

## Bundle and signing order

The bundle is signed inside-out, one item at a time; `--deep` is not used. Nested Mach-O files are found with
`find` + `file`, never from a hardcoded list.

```mermaid
flowchart LR
  A[libweavie_pty.dylib<br/>--timestamp] --> E
  B[weavie-pty-launcher] --> E
  C[weavie-hook-relay<br/>weavie-mcp-proxy] --> E
  D[script-bin/weavie] --> E
  E[Weavie.app<br/>-o runtime --timestamp] --> F[verify --strict]
```

- Executables: `codesign -f -s "$ID" --timestamp -o runtime -i io.github.kapps.weavie.<name>`.
- The dylib gets `--timestamp` and no entitlements.
- The app has **no entitlements**: Native AOT needs no `allow-jit`, WKWebView's JIT runs in WebKit's own process,
  and every non-system library is signed by the same team. `src/Weavie.Mac/Entitlements.plist` is deleted.
- Two items sit outside Apple's bundle layout: `libweavie_pty.dylib` (Apple puts dylibs in `Contents/Frameworks/`)
  and `script-bin/weavie` (Apple says not to group nested code in subdirectories). Both are proven or moved by the
  first notarized build.

The hardened runtime constrains only Weavie's own processes. Children it spawns (claude, git, language servers,
npm, uv and binary ACP agents) run as they do today. Weavie never marks its own downloads with quarantine.

## Release pipeline

```mermaid
flowchart LR
  P[publish macos<br/>selected source<br/>no secrets] -->|unsigned .app zip| S
  S[sign-macos<br/>trusted workflow scripts<br/>env: macos-signing] -->|signed, stapled zip| R[release]
```

`sign-macos` runs on a hosted macOS runner in the `macos-signing` environment, which holds the secrets below as
environment secrets, never repository secrets. That environment allows only
`main` to deploy and needs no reviewer, so PR runs (`refs/pull/*/merge`) never receive its secrets and releases
need no approval click.

| Secret | Content |
| --- | --- |
| `MACOS_CERT_P12` | base64 Developer ID Application identity |
| `MACOS_CERT_PASSWORD` | its export password |
| `NOTARY_KEY_P8` | App Store Connect team key |
| `NOTARY_KEY_ID`, `NOTARY_ISSUER_ID` | key and issuer ids |

`APPLE_TEAM_ID` is a repository variable.

The job imports the identity into a temporary keychain, signs, submits the zip with
`notarytool submit --wait --output-format json`, and fails unless the status is `Accepted`, printing
`notarytool log` when it is not. It then staples and validates the `.app`, requires `spctl` to report
`Notarized Developer ID`, and re-zips the app with `ditto`. Both channels are notarized.

## Auto-update

Requirements on the desktop self-updater (designed separately on `research/client-auto-update`): it downloads
without quarantine, so Gatekeeper does not assess the replacement bundle. Before swapping, the updater checks the new bundle against the running
app's own designated requirement. A translocated app asks the user to move it to `/Applications` and is not
updated in place. Same-Team-ID signing is what lets an app replace its own bundle under App Management.

## Not included

- A universal (x64) build: Intel Macs end at macOS 26, and adding one later is a `lipo` before signing.
- A DMG: the zip stays the single macOS asset.
