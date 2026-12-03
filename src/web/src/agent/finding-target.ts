import { createEffect, onCleanup } from "solid-js";
import type { ClientSession } from "../bridge";
import { defaultTarget, ownedTarget, ownOnFocus, releaseTarget } from "./agent-command-owner";
import type { createFindingNavigation } from "./finding-navigation";

const context = "agentFindingFocused";

/** What the finding commands act on: one findings card. */
export interface FindingTarget {
  session: ClientSession;
  comment: () => boolean;
  step: (direction: 1 | -1) => boolean;
  play: () => boolean;
  focus: () => boolean;
}

/** The findings card the finding commands act on in `session`: a focused side conversation's, else the current. */
export function findingTarget(session: ClientSession | null): FindingTarget | undefined {
  const target = ownedTarget<FindingTarget>(context);
  return target?.session === session ? target : undefined;
}

/** A deliberate move in the main transcript leaves a previously focused side conversation. */
export function leaveAsideFinding(session: ClientSession): void {
  if (findingTarget(session)) releaseTarget(context);
}

/**
 * Makes findings card `cardId` the finding commands' target: while it is the main transcript's current card, or, in
 * a side conversation, once pressed or focused. Returns the card's press and focus handler.
 */
export function bindFindingTarget(
  cardId: string,
  navigation: ReturnType<typeof createFindingNavigation> | undefined,
  target: FindingTarget,
): (event: Event) => void {
  if (!navigation) return ownOnFocus(context, () => target);
  createEffect(() => {
    if (navigation.card()?.id === cardId) onCleanup(defaultTarget(context, target));
  });
  return () => {
    leaveAsideFinding(target.session);
    navigation.select(cardId);
  };
}
