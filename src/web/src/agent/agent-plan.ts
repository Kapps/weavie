import type { AgentPaneUpdate } from "../bridge";

export interface AgentPlanIdentity {
  providerId: string;
  conversationId: string | null;
  itemId: string;
  threadId: string;
  turnId: string;
}

export function planIdentity(message: AgentPaneUpdate): AgentPlanIdentity | null {
  if (
    !isIdentifier(message.threadId) ||
    !isIdentifier(message.turnId) ||
    !isIdentifier(message.itemId) ||
    ((typeof message.text !== "string" || message.text.trim().length === 0) && !message.planPath)
  ) {
    return null;
  }
  return {
    providerId: message.providerId,
    conversationId: message.conversationId ?? null,
    itemId: message.itemId,
    threadId: message.threadId,
    turnId: message.turnId,
  };
}

function isIdentifier(value: unknown): value is string {
  return typeof value === "string" && value.length > 0;
}
