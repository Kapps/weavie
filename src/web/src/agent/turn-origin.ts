import type { AgentTurnOrigin } from "../messaging/protocol-types";

/** The heading a prompt the user did not type reads under, or null for the user's own. */
export function originHeading(origin: AgentTurnOrigin | null | undefined): string | null {
  if (origin?.kind === "session") return `From ${origin.title}`;
  return origin?.kind === "script" ? `Script: ${origin.names.join(", ")}` : null;
}
