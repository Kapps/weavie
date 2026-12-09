import { onCleanup } from "solid-js";
import { insideOmnibar } from "../chrome/omnibar-controller";
import { setContext } from "../commands/context";
import { type CommandHandler, registerCommand } from "../commands/registry";

const owners = new Map<string, () => void>();
const targets = new Map<string, () => unknown>();
const defaults = new Map<string, unknown>();

/** Supplies a selected row's command target while no more specific surface owns it. */
export function defaultTarget<T>(context: string, target: T): () => void {
  defaults.set(context, target);
  setContext(context, true);
  return () => {
    if (defaults.get(context) !== target) return;
    defaults.delete(context);
    setContext(context, owners.has(context));
  };
}

/** Releases an explicitly focused target, exposing the selected row again. */
export function releaseTarget(context: string): void {
  owners.get(context)?.();
}

/**
 * Gives `element` command `commandId` until the user moves on: a press anywhere but the element and the omnibar
 * (where the command is run from) releases it, and so does the next owner. Focus moves don't, since the pane moves
 * focus itself (to the composer after an attachment). A press inside the element releases it too when
 * `pressReleases`, for owners whose state that press clears (a text highlight).
 */
export function ownCommand(
  commandId: string,
  context: string,
  element: Element,
  run: CommandHandler,
  pressReleases: boolean,
): () => void {
  return own(commandId, context, element, pressReleases, registerCommand(commandId, run));
}

/**
 * Makes `target` what context `context`'s commands act on, under {@link ownCommand}'s release rules; the commands
 * keep one handler that reads it with {@link ownedTarget}.
 */
function ownTarget<T>(context: string, element: Element, target: () => T): () => void {
  const release = own(context, context, element, false, () => targets.delete(context));
  targets.set(context, target);
  return release;
}

/**
 * A press and focus handler that makes `target()` what context `context`'s commands act on, released with the
 * reactive owner it is created in.
 */
export const ownOnFocus = <T>(context: string, target: () => T): ((event: Event) => void) =>
  onFocus(context, (element) => ownTarget(context, element, target));

/** A press and focus handler that gives its element command `commandId`, released with the reactive owner. */
export const ownCommandOnFocus = (
  commandId: string,
  context: string,
  run: CommandHandler,
): ((event: Event) => void) =>
  onFocus(commandId, (element) => ownCommand(commandId, context, element, run, false));

function onFocus(key: string, acquire: (element: Element) => () => void): (event: Event) => void {
  let release: (() => void) | null = null;
  onCleanup(() => release?.());
  return (event) => {
    if (!ownsCommand(key, release)) release = acquire(event.currentTarget as Element);
  };
}

/** The target that owns context `context`, if one does. */
export function ownedTarget<T>(context: string): T | undefined {
  return (targets.get(context)?.() ?? defaults.get(context)) as T | undefined;
}

/** Whether `release` is the current owner's release for `key`, a command id or a target's context. */
export function ownsCommand(key: string, release: (() => void) | null): boolean {
  return release !== null && owners.get(key) === release;
}

function own(
  key: string,
  context: string,
  element: Element,
  pressReleases: boolean,
  off: () => void,
): () => void {
  owners.get(key)?.();
  setContext(context, true);
  const onPress = (event: Event): void => {
    const target = event.target as Node | null;
    if (insideOmnibar(target) || (!pressReleases && element.contains(target))) return;
    release();
  };
  const release = (): void => {
    if (owners.get(key) !== release) return;
    owners.delete(key);
    document.removeEventListener("pointerdown", onPress, true);
    off();
    setContext(context, defaults.has(context));
  };
  document.addEventListener("pointerdown", onPress, true);
  owners.set(key, release);
  return release;
}
