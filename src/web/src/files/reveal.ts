import type { ClientSession } from "../bridge";

/** A one-based line or a decoded fragment within the target document. */
export type FileAnchor = number | string | undefined;

/** Opens the file at its anchor, or keeps the tab's position for a plain open. */
export function revealFileIn(
  session: ClientSession | null,
  path: string,
  anchor: FileAnchor,
  preview: boolean,
): void {
  session?.feature("files").publish("reveal", {
    path,
    line: typeof anchor === "number" ? anchor : null,
    ...(typeof anchor === "string" ? { fragment: anchor } : {}),
    preview,
  });
}
