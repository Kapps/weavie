import { createSignal } from "solid-js";
import { formatKeyHint, indexedKeyLabel, keyHint, keyHintInCatalog, keyLabel } from "./key-hint";
import { getKeybindings, onCommandsChanged } from "./registry";

// App-lifetime subscription: visible key labels re-resolve when the catalog/keybindings change.
const [version, setVersion] = createSignal(0);
onCommandsChanged(() => setVersion((current) => current + 1));

/** `keyLabel` that tracks catalog changes — use for key text rendered on screen, not tooltips. */
export function liveKeyLabel(commandId: string): string {
  version();
  return keyLabel(commandId);
}

/** `keyHint` that tracks catalog changes. */
export function liveKeyHint(commandId: string): string {
  version();
  return keyHint(commandId);
}

/** Live shortcuts for an action owned by a specific backend. */
export function liveKeyHintInCatalog(backendId: string, ...commands: string[]): string {
  version();
  return keyHintInCatalog(backendId, ...commands);
}

/** A target-specific tooltip includes only bindings whose arguments select that target. */
export function liveKeyHintForArgs(commandId: string, matches: (args: unknown) => boolean): string {
  version();
  return formatKeyHint(
    getKeybindings()
      .filter((binding) => binding.command === commandId && matches(binding.args))
      .map((binding) => binding.key),
  );
}

/** `indexedKeyLabel` that tracks catalog changes. */
export function liveIndexedKeyLabel(commandId: string, index: number): string {
  version();
  return indexedKeyLabel(commandId, index);
}
