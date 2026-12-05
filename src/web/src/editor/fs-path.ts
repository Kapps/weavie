// Lowercase the drive letter before building a `file://` URI. The file:// scheme matches case-sensitively and
// VSCode's convention is a lowercase drive, so without this a `C:`-spelled change event would never match an
// open `c:`-spelled model and the working copy would never reload.
export function canonicalFsPath(path: string): string {
  return path.replace(/^([A-Za-z]):/, (_match, drive: string) => `${drive.toLowerCase()}:`);
}

/// The host-native path of a `file://` URI. Never use `.fsPath` for this: it renders in the *browser's* OS
/// convention (backslashes whenever the client is Windows), mangling a POSIX host's path in a remote session.
/// Drive paths render as `c:/…` (.NET accepts `/` on Windows), UNC keeps its authority, POSIX passes through.
export function uriHostPath(uri: { authority: string; path: string }): string {
  if (uri.authority.length > 0 && uri.path.length > 1) {
    return `//${uri.authority}${uri.path}`;
  }
  if (/^\/[A-Za-z]:/.test(uri.path)) {
    const stripped = uri.path.charAt(1).toLowerCase() + uri.path.slice(2);
    // A bare `c:` is drive-relative (CWD-resolved) on Windows; the URI means the drive root, so say so.
    return stripped.length === 2 ? `${stripped}/` : stripped;
  }
  return uri.path;
}

// A looser identity key for "same file?" comparison only — never to open, read, display, or persist. Folds
// the WSL `/mnt/<drive>/` mount onto `<drive>:`, unifies separators, drops a trailing slash, and lowercases.
export function normalizePath(path: string): string {
  return (
    path
      .replace(/\\/g, "/")
      // WSL drive mount: `/mnt/c/Users/...` ⇒ `c:/Users/...`. The lookahead keeps a real directory like
      // `/mnt/claude` (letters past the first) from being mistaken for a drive mount.
      .replace(/^\/mnt\/([a-zA-Z])(?=\/|$)/, (_match, drive: string) => `${drive}:`)
      // A file path never ends in a slash; fold `C:\foo\` onto `C:\foo`.
      .replace(/\/+$/, "")
      .toLowerCase()
  );
}

/** Collapses `.` and `..` segments, as a link relative to a document produces. */
export function collapseDotSegments(path: string): string {
  const parts: string[] = [];
  for (const part of path.split(/(?<=[\\/])/)) {
    if (/^\.[\\/]?$/.test(part)) continue;
    if (/^\.\.[\\/]?$/.test(part) && parts.length > 1) parts.pop();
    else parts.push(part);
  }
  return parts.join("");
}

/** The file a relative `address` written in the document at `documentPath` names. */
export function resolveBeside(documentPath: string, address: string): string {
  return collapseDotSegments(documentPath.replace(/[\\/][^\\/]*$/, "/") + address);
}

/** Whether `address` names a URL scheme; a Windows drive path does not. */
export function hasUrlScheme(address: string): boolean {
  return /^[A-Za-z][A-Za-z\d+.-]*:/.test(address) && !/^[A-Za-z]:[\\/]/.test(address);
}

/// True when both strings name the same on-disk file, ignoring drive-letter case, separators, the WSL
/// `/mnt/<drive>/` prefix, a trailing slash, and filename case. Use for every "already open?" tab comparison.
export function samePath(a: string, b: string): boolean {
  return normalizePath(a) === normalizePath(b);
}

/// A worktree root canonicalized for prefix/glob matching: lowercased drive, forward slashes, no trailing
/// slash. BOTH an LSP client's documentSelector `pattern` (`<base>/**`) and the model→worktree mapping use
/// this, so "which client owns a file" and "which client's glob matches it" apply the identical casing/separator
/// rule and can never disagree (a mismatch would silently drop intelligence for the file).
export function worktreeMatchBase(path: string): string {
  return canonicalFsPath(path).replace(/\\/g, "/").replace(/\/+$/, "");
}

/// True when `path` is `root` itself or lies under it, using worktreeMatchBase normalization.
export function isUnderRoot(path: string, root: string): boolean {
  const base = worktreeMatchBase(root);
  const target = worktreeMatchBase(path);
  return target === base || target.startsWith(`${base}/`);
}

/**
 * Whether `path` lives outside the checkout. A null root means the file index hasn't arrived yet — unknown is
 * not outside, so nothing is flagged before we can tell.
 */
export function isOutsideWorkspace(path: string, root: string | null): boolean {
  return root !== null && !isUnderRoot(path, root);
}

/** The final path segment (file name) of a path, keeping its original casing. */
export function basename(path: string): string {
  const parts = path.split(/[\\/]/).filter((part) => part.length > 0);
  return parts.length > 0 ? (parts[parts.length - 1] as string) : path;
}

/** The file name's extension, lowercased, without the dot ("" when there is none). */
export function extensionOf(path: string): string {
  const name = basename(path);
  const dot = name.lastIndexOf(".");
  return dot === -1 ? "" : name.slice(dot + 1).toLowerCase();
}

/// Path of `path` relative to workspace `root`, keeping the original separators and casing (the prefix is
/// matched case- and separator-insensitively). Returns the file name when they're the same path and the
/// untouched `path` when it lies outside the root — a file with no place under the repo has no repo-relative
/// form, so its own path is the honest answer.
export function repoRelativePath(root: string, path: string): string {
  const rest = pathBelow(root, path);
  return rest === null ? path : rest === "" ? basename(path) : rest.slice(1);
}

/** How a path reads to the user: relative inside the checkout, `~`-relative under home, and whole elsewhere. */
export function displayPath(path: string, root: string | null, home: string | null): string {
  if (root !== null && pathBelow(root, path) !== null) return repoRelativePath(root, path);
  const rest = home === null ? null : pathBelow(home, path);
  return rest === null ? path : `~${rest}`;
}

// What follows `root` in `path` from its separator on ("" for `root` itself), or null when it lies outside.
function pathBelow(root: string, path: string): string | null {
  const normalize = (value: string): string =>
    value.replace(/\\/g, "/").replace(/\/+$/, "").toLowerCase();
  const normalizedRoot = normalize(root);
  const normalizedPath = normalize(path);
  if (normalizedPath === normalizedRoot) return "";
  return normalizedPath.startsWith(`${normalizedRoot}/`)
    ? path.slice(root.replace(/[\\/]+$/, "").length)
    : null;
}
