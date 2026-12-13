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

function normalizedSeparators(path: string): string {
  // A single leading slash is POSIX, where a backslash belongs to the filename.
  if (!path.startsWith("/") || path.startsWith("//")) path = path.replaceAll("\\", "/");
  return path.replace(/\/+$/, "");
}

/** Identity of a host-native path. Only Windows drive and UNC paths fold filename case. */
export function normalizePath(path: string): string {
  const key = normalizedSeparators(path);
  return /^(?:[A-Za-z]:|\/\/)/.test(key) ? key.toLowerCase() : key;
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

/** Whether the two host paths name the same file. */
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

/** `path` relative to `root`, as `path` spells it ("" for `root` itself), or null when outside. */
export function pathUnder(root: string, path: string): string | null {
  return pathBelow(root, path)?.slice(1) ?? null;
}

/** The repo-relative spelling, the root's own name, or the original path if it lies outside the repo. */
export function repoRelativePath(root: string, path: string): string {
  const rest = pathUnder(root, path);
  return rest === null ? path : rest === "" ? basename(path) : rest;
}

/** How a path reads to the user: relative inside the checkout, `~`-relative under home, and whole elsewhere. */
export function displayPath(path: string, root: string | null, home: string | null): string {
  if (root !== null && pathBelow(root, path) !== null) return repoRelativePath(root, path);
  const rest = home === null ? null : pathBelow(home, path);
  return rest === null ? path : `~${rest}`;
}

// What follows `root` in `path` from its separator on ("" for `root` itself), or null when it lies outside.
function pathBelow(root: string, path: string): string | null {
  const normalizedRoot = normalizePath(root);
  const normalizedPath = normalizePath(path);
  if (normalizedPath === normalizedRoot) return "";
  if (!normalizedPath.startsWith(`${normalizedRoot}/`)) return null;
  return path.slice(normalizedSeparators(root).length);
}
