import { hasUrlScheme, isUnderRoot, resolveBeside } from "../fs-path";

/** Whether an image address names a workspace file; the browser loads every other address itself. */
export const isWorkspaceAddress = (address: string): boolean =>
  !hasUrlScheme(address) && !address.startsWith("//");

/**
 * The file a workspace image address written in `documentPath` names: beside the document, or under the
 * workspace `root` when it opens with a slash, as GitHub reads it. Null until the root that reading needs is known.
 */
export function workspaceImagePath(
  address: string,
  documentPath: string,
  root: string | null,
): string | null {
  const path = decoded(address.replace(/[?#].*$/, ""));
  if (/^[A-Za-z]:[\\/]/.test(path)) return path;
  if (!/^[\\/]/.test(path)) return resolveBeside(documentPath, path);
  if (root === null) return null;
  return isUnderRoot(path, root) ? path : root.replace(/[\\/]$/, "") + path;
}

// A name holding a bare `%` is not percent-encoded, so it is read as written.
function decoded(address: string): string {
  try {
    return decodeURIComponent(address);
  } catch {
    return address;
  }
}
