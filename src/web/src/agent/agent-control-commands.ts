import type { AgentControlAxis, AgentControlState } from "../bridge";
import { CommandIds } from "../commands/types";

/** The command that drives `axis`; the host names the plan and fast controls, the rest go by the protocol's kind. */
export function agentControlCommand(
  axis: AgentControlAxis,
  roles: Pick<AgentControlState["roles"], "plan" | "fast">,
): string | null {
  if (axis.id === roles.plan) return CommandIds.togglePlanMode;
  if (axis.id === roles.fast) return CommandIds.toggleFastMode;
  if (axis.id === "model" || axis.category === "model") return CommandIds.selectModel;
  if (axis.id === "effort" || axis.id === "reasoning" || axis.category === "thought_level") {
    return CommandIds.selectEffort;
  }
  if (axis.id === "approval" || axis.id === "approvalPolicy" || axis.category === "approval") {
    return CommandIds.selectApprovalPolicy;
  }
  if (axis.id === "sandbox" || axis.category === "sandbox") {
    return CommandIds.selectSandbox;
  }
  return null;
}

export function agentControlForCommand(
  state: Pick<AgentControlState, "axes" | "roles">,
  commandId: string,
): AgentControlAxis | undefined {
  return state.axes.find((axis) => agentControlCommand(axis, state.roles) === commandId);
}
