import { createEffect, onCleanup } from "solid-js";
import type { ClientSession } from "../bridge";
import { defaultTarget, ownedTarget, ownOnFocus, releaseTarget } from "./agent-command-owner";
import type { createFindingNavigation } from "./finding-navigation";

const context = "agentFindingFocused";

interface FindingComment {
  session: ClientSession;
  comment: () => boolean;
}

export function findingComment(session: ClientSession | null) {
  const target = ownedTarget<FindingComment>(context);
  return target?.session === session ? target.comment : undefined;
}

/** A deliberate move in the main transcript leaves a previously focused side conversation. */
export function leaveAsideFinding(session: ClientSession): void {
  if (findingComment(session)) releaseTarget(context);
}

export function bindFindingComment(
  session: ClientSession,
  id: string,
  navigation: ReturnType<typeof createFindingNavigation> | undefined,
  comment: () => boolean,
): (event: Event) => void {
  const target = { session, comment };
  if (!navigation) return ownOnFocus(context, () => target);
  createEffect(() => {
    if (navigation.current()?.id === id) onCleanup(defaultTarget(context, target));
  });
  return () => {
    leaveAsideFinding(session);
    navigation.select(id);
  };
}
