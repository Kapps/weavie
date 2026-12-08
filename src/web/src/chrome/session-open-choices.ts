import type { BranchChoices } from "../bridge";
import type { BranchChoice } from "./BranchTypeahead";

/** Whether the typed text is the repo's own folder. No branch can be named as an absolute path, so it is never both. */
export function opensFolder(known: BranchChoices | null, typed: string): boolean {
  return known !== null && typed.trim() === known.folder.path;
}

/**
 * What "Open a branch or folder" lists for the typed text: the repo's own folder first, found by its path or by
 * the branch checked out there, then the branches containing the text. An exact match is left out.
 */
export function sessionOpenChoices(known: BranchChoices | null, typed: string): BranchChoice[] {
  if (known === null) {
    return [];
  }
  const text = typed.trim();
  const q = text.toLowerCase();
  const { path, branch } = known.folder;
  const folder =
    text !== path && [path, branch ?? ""].some((name) => name.toLowerCase().includes(q))
      ? [{ value: path, note: branch === null ? "Folder" : `Folder, on ${branch}` }]
      : [];
  return [
    ...folder,
    ...known.branches
      .filter((name) => name !== text && name.toLowerCase().includes(q))
      .map((value) => ({ value, note: null })),
  ];
}
