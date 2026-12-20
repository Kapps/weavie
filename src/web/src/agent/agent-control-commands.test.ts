import { describe, expect, it } from "vitest";
import type { AgentControlAxis } from "../bridge";
import { CommandIds } from "../commands/types";
import { agentControlCommand, agentControlForCommand } from "./agent-control-commands";
import { NO_AGENT_ROLES } from "./agent-roles";

function axis(id: string, category: string | null, values: string[]): AgentControlAxis {
  return {
    id,
    category,
    label: id,
    description: null,
    kind: "select",
    value: values[0]!,
    valueLabel: values[0]!,
    options: values.map((value) => ({
      id: value,
      label: value,
      description: null,
      group: null,
    })),
  };
}

describe("control commands", () => {
  const permission = axis("mode", "mode", ["read-only", "auto", "full-access"]);
  const planning = axis("provider-planning", "collaboration_mode", ["default", "plan"]);
  const fast = axis("fast-mode", "speed", ["off", "on"]);
  const roles = { ...NO_AGENT_ROLES, plan: planning.id, fast: fast.id };

  it("takes the plan and fast controls from the host, whatever their ids", () => {
    expect(agentControlCommand(permission, roles)).toBeNull();
    expect(agentControlCommand(planning, roles)).toBe(CommandIds.togglePlanMode);
    expect(agentControlCommand(fast, roles)).toBe(CommandIds.toggleFastMode);
    expect(
      agentControlForCommand(
        { axes: [permission, planning, fast], roles: { ...NO_AGENT_ROLES, ...roles } },
        CommandIds.toggleFastMode,
      ),
    ).toBe(fast);
  });

  it("uses the host's access controls even with provider-specific ids", () => {
    const access = { ...roles, approval: "ask", sandbox: "boundary" };
    expect(agentControlCommand(axis("ask", null, ["on"]), access)).toBe(
      CommandIds.selectApprovalPolicy,
    );
    expect(agentControlCommand(axis("boundary", null, ["off"]), access)).toBe(
      CommandIds.selectSandbox,
    );
    expect(agentControlCommand(axis("sandbox", null, ["on"]), NO_AGENT_ROLES)).toBeNull();
  });

  it("names neither when the host reports none", () => {
    expect(agentControlCommand(planning, NO_AGENT_ROLES)).toBeNull();
    expect(agentControlCommand(fast, NO_AGENT_ROLES)).toBeNull();
  });

  it("finds the model and effort by the protocol's kind", () => {
    expect(agentControlCommand(axis("m", "model", ["a"]), NO_AGENT_ROLES)).toBe(
      CommandIds.selectModel,
    );
    expect(agentControlCommand(axis("e", "thought_level", ["a"]), NO_AGENT_ROLES)).toBe(
      CommandIds.selectEffort,
    );
  });
});
