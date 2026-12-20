import { formatKey } from "./keybindings";
import { findCommand, findCommandInCatalog, getKeybindings } from "./registry";

/** A parenthesized shortcut list for a tooltip, empty when no binding applies. */
export function formatKeyHint(keys: string[]): string {
  return keys.length ? ` (${keys.map(formatKey).join(" / ")})` : "";
}

/** One backend catalog's effective shortcuts for the commands that invoke an action. */
export function keyHintInCatalog(backendId: string, ...commands: string[]): string {
  return formatKeyHint(commands.flatMap((id) => findCommandInCatalog(backendId, id)?.keys ?? []));
}

/**
 * A command's effective shortcut as a label suffix (" (Ctrl+…)"), read live from the catalog so buttons
 * advertise the real (user-overridable) binding; empty when the command is unbound.
 */
export function keyHint(commandId: string): string {
  return formatKeyHint(findCommand(commandId)?.keys ?? []);
}

/**
 * A command's first effective binding as a bare key label ("Esc"), for inline hint copy; empty when
 * the command is unbound.
 */
export function keyLabel(commandId: string): string {
  const key = findCommand(commandId)?.keys[0];
  return key === undefined ? "" : formatKey(key);
}

/** The key bound to a command with `{ index }` args (Ctrl+3 for pane 3); empty when that index is unbound. */
export function indexedKeyLabel(commandId: string, index: number): string {
  const binding = getKeybindings().find(
    (candidate) =>
      candidate.command === commandId &&
      (candidate.args as { index?: unknown } | undefined)?.index === index,
  );
  return binding === undefined ? "" : formatKey(binding.key);
}
