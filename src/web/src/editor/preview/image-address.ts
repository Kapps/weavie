import { hasUrlScheme, isUnderRoot, resolveBeside } from "../fs-path";

/** Whether an image address names a workspace file; the browser loads every other address itself. */
export const isWorkspaceAddress = (address: string): boolean =>
  !hasUrlScheme(address) && !address.startsWith("//");

/** The file a workspace image address names: under `root` after a slash (null until it is known), else beside the document. */
export function workspaceImagePath(
  address: string,
  documentPath: string,
  root: string | null,
): string | null {
  let path = decoded(address.replace(/[?#].*$/, "")).replace(/\/{2,}/g, "/");
  const base = root?.replace(/[\\/]$/, "");
  if (!path.startsWith("/")) {
    if (base === undefined || !isUnderRoot(documentPath, base))
      return resolveBeside(documentPath, path);
    path = `${documentPath
      .slice(base.length)
      .replace(/\\/g, "/")
      .replace(/\/[^/]*$/, "")}/${path}`;
  } else if (base === undefined) return null;
  // Dot segments resolve inside the workspace, so no address climbs above its root.
  const kept: string[] = [];
  for (const part of path.split("/")) {
    if (part === "..") kept.pop();
    else if (part !== "." && part !== "") kept.push(part);
  }
  return [base, ...kept].join("/");
}

// A name holding a bare `%` is not percent-encoded, so it is read as written.
function decoded(address: string): string {
  try {
    return decodeURIComponent(address);
  } catch {
    return address;
  }
}

/** A `srcset` as `[address, descriptor?]` candidates: an address runs to the next space, so it may hold commas. */
export const srcsetCandidates = (value: string): string[][] =>
  [...value.matchAll(/[\s,]*(\S*[^\s,])(?:\s+([^,]*))?/g)].map(
    ([, address = "", descriptor = ""]) =>
      descriptor.trim() === "" ? [address] : [address, descriptor.trim()],
  );
