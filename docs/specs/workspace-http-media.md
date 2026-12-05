# Workspace HTTP media

**Status:** implemented.

## Decision

Every HostCore owns one `WorkspaceHttpServer` from `Weavie.Hosting`. Windows, macOS, Linux, and Headless use
that exact Kestrel implementation for the workspace app and file data plane. Native shells retain their
in-process WebView message bridges for control messages; Headless attaches its WebSocket bridge to the same
server. Welcome-only windows may retain native resource schemes because no workspace or HostCore exists yet.

Native servers bind only to `127.0.0.1` on an OS-assigned port and mint a 256-bit token. Headless local mode
does the same on its selected loopback port; remote mode uses the runner-derived worker token and network binding. Index,
media, bridge, control, and unknown routes are default-deny; hashed static assets are public. The document uses
`Referrer-Policy: no-referrer` so its token is not sent to external navigations.

## Media scope

`/weavie-media` requires all of:

- the server token;
- an exact currently loaded `HostSession.Id`;
- a passive-media content type — `image/*` (except `image/svg+xml`) or `video/*`.

The route serves any path the editor can open, matching the bridge-backed file provider so the two do not
maintain competing validators. The content-type gate is the security-relevant one: it stops active content
(HTML, SVG) being served same-origin regardless of where the file lives. Missing, unloaded, malformed, and
non-media requests all return 404.

A token-authenticated media request also answers `Access-Control-Allow-Origin: *`, as `/weavie-agent-history` does,
so a remote client can fetch an image into a same-origin blob and crop it; a cookie-only request from another origin
is refused.

## Markdown preview images

The Markdown file preview points each image addressed by workspace path straight at `/weavie-media` for the
session that owns the tab; the address rules are in
[Editable Markdown preview](markdown-editable-preview.md#images). The address is rewritten on the sanitized
fragment, before it joins the page, so the browser never requests it from Weavie's own URL. A file keeps one
revision per session until a file-change push names it or a sync follows a reconnect, so a rebuilt block or a
reopened preview reuses the image the browser holds and a changed file redraws. Revisions come from the counter
media tabs use, so no two URLs for one file ever share one.

## Agent images

Images in an agent's reply render as inert placeholders that the pane loads into same-origin blob URLs. A workspace
path loads from `/weavie-media`. An `https` address loads from `/weavie-agent-image?slot&incarnation&url`, which
requires the token (or same-origin cookie) and the exact loaded session, and fetches the image from the host, the
machine the agent runs on:

- https only, on the default port, with no user name;
- the response must be `image/*` other than `image/svg+xml`, and at most 20 MiB;
- the `agent.remoteImages` setting, on by default, is read per fetch.

A refusal answers 422 with its reason as plain text, which the pane shows in the image's place. The fetch ends with
the request or the session, never on a timer.

## HTML preview assets

An `.html` preview renders the live working copy in `<iframe sandbox="allow-scripts" srcdoc>` — no
`allow-same-origin`, so the page runs with an opaque origin and cannot touch Weavie's document, storage, cookies,
or bridge. Its relative URLs resolve through an injected `<base>` pointing at `/weavie-preview/{grant}/<folder>/`.

- The pane requests a grant over the session bus (`files.previewGrant`) and revokes it on unmount
  (`files.previewRelease`); the page disconnecting or the session unloading revokes all of its grants.
- A grant is 128 random bits bound to one page and one loaded session, and reads only that session's workspace.
  A file outside it, or in a hidden folder, is refused in the pane instead of rendering with broken assets.
- The route is exempt from the token/cookie gate because an opaque-origin frame can send neither; the grant is
  the only credential, and the page can read it, so no workspace token ever appears in the frame.
- Each segment is matched against its real on-disk entry: hidden entries (dot names like `.git` and `.env`, even via a
  Windows 8.3 short name, and Windows hidden-attribute files), drive/stream syntax, and symlinks return 404.
- Responses carry `Content-Security-Policy: sandbox allow-scripts` (a directly opened asset still gets no
  origin) and `Access-Control-Allow-Origin: *` (the null-origin frame loads modules, `fetch`, and fonts in CORS
  mode without credentials).

Residual risk: the page has network access, so a hostile `.html` the user chooses to preview can read
non-hidden workspace files and send them elsewhere. Preview is opt-in per file; the sandbox protects Weavie
itself, not the workspace from the page.

## HTTP behavior

The endpoint opens a `FileStream` with asynchronous sequential access and returns ASP.NET Core's range-enabled
file result. It never reads a whole file and never enters the UI dispatcher. The framework supplies full,
prefix/suffix/open Range responses, 206/416, HEAD, `If-Range`, and cancellation. Responses include a weak
mtime/size ETag, Last-Modified, `Cache-Control: private, no-cache`, and `nosniff`.

The web builds the URL from the backend's resource descriptor plus session/path/revision. The page-serving
server injects an origin-relative base so a reverse-proxied remote worker uses the browser's authoritative
origin; remote-agent handshakes return an absolute bridge/resource pair and replace both on reconnect. An
open tab keeps the same URL across pane and session remounts, so the browser reuses what it holds. A browser
redraws an image it holds for a URL without asking the host, whatever `Cache-Control` says, so the revision is
one the page has not used before: the tab takes a new one when it opens, on each file-change push for its
path, and on each sync after a reconnect.

The removed path was `fs-stat` → `fs-read-bytes` → host `ReadAllBytes`/base64 JSON → browser JSON parse/`atob`
and byte copy → Blob URL. Removing it also removes the media size cap and its extra stat round trip.
