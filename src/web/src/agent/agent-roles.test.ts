import { describe, expect, it } from "vitest";
import type { AgentControlAxis, AgentControlState } from "../bridge";
import {
  changedAxes,
  changedGlyph,
  NO_AGENT_ROLES,
  roleMenuOptions,
  roleMenuPick,
  roleMenuValue,
} from "./agent-roles";

function axis(
  id: string,
  category: string | null,
  value: string,
  values: string[],
): AgentControlAxis {
  return {
    id,
    category,
    label: id,
    description: null,
    kind: "select",
    value,
    valueLabel: value,
    options: values.map((option) => ({
      id: option,
      label: option,
      description: null,
      group: null,
    })),
  };
}

const model = axis("model", "model", "opus", ["opus", "haiku"]);
const effort = axis("effort", "thought_level", "high", ["high", "xhigh"]);
const fast = axis("fast", "speed", "on", ["off", "on"]);
const ultra = axis("ultracode", "model_config", "on", ["on", "off"]);
const mode = axis("mode", "mode", "plan", ["default", "plan", "bypass"]);
const axes = [model, effort, fast, ultra, mode];

function state(
  roles: Partial<AgentControlState["roles"]>,
): Pick<AgentControlState, "axes" | "roles"> {
  return { axes, roles: { ...NO_AGENT_ROLES, plan: "mode", fast: "fast", ...roles } };
}

describe("what the bar shows beside the model", () => {
  it("shows nothing for an untouched role", () => {
    expect(changedAxes(state({ role: "builder" }))).toEqual([]);
  });

  it("shows a changed effort, fast mode and mode, and leaves any other change to the mark", () => {
    const changed = state({
      role: "builder",
      edited: true,
      changed: ["effort", "fast", "ultracode", "mode"],
    });

    expect(changedAxes(changed)).toEqual([effort, fast, mode]);
  });

  it("draws fast mode and plan mode as icons and everything else as its value", () => {
    const roles = state({}).roles;

    expect(changedGlyph(fast, roles)).toBe("fast");
    expect(changedGlyph(mode, roles)).toBe("plan");
    expect(changedGlyph({ ...mode, value: "bypass" }, roles)).toBeNull();
    expect(changedGlyph(effort, roles)).toBeNull();
  });
});

describe("the role menu", () => {
  const roles = state({
    role: "builder",
    defaultRole: "builder",
    edited: true,
    changed: ["effort"],
    available: [
      { name: "planner", model: "Fable", summary: "Fable · Xhigh", unavailable: null },
      { name: "builder", model: "Opus", summary: "Opus · Xhigh", unavailable: null },
      { name: "reviewer", model: "astra", summary: "astra", unavailable: "Runs on Codex" },
    ],
  });

  it("lists roles, then every control, then the actions, with a rule between the parts", () => {
    const rows = roleMenuOptions(roles, () => "");

    expect(rows.map((row) => row.label)).toEqual([
      "planner",
      "builder",
      "reviewer",
      "model",
      "effort",
      "fast",
      "ultracode",
      "mode",
      "Reset to builder",
      "Save as role…",
      "Make default",
      "Set default permissions…",
    ]);
    expect(rows.filter((row) => row.rule).map((row) => row.label)).toEqual([
      "model",
      "Reset to builder",
    ]);
  });

  it("stars the default, ticks the session's role, marks what changed and greys what can't be taken", () => {
    const rows = roleMenuOptions(roles, () => "");
    const row = (label: string) => rows.find((candidate) => candidate.label === label)!;

    expect(row("builder")).toMatchObject({ starred: true, detail: "Opus · Xhigh" });
    expect(row("builder").id).toBe(roleMenuValue(roles.roles));
    expect(row("effort")).toMatchObject({ marked: true, detail: "high" });
    expect(row("model").marked).toBe(false);
    expect(row("reviewer")).toMatchObject({ unavailable: true, description: "Runs on Codex" });
  });

  it("offers no reset for an untouched role and locks roles and actions while a stage holds", () => {
    const untouched = roleMenuOptions(state({ role: "builder" }), () => "");
    const locked = roleMenuOptions(
      state({
        role: "planner",
        locked: "The workflow stage is running on planner",
        available: roles.roles.available,
      }),
      () => "",
    );

    expect(untouched.map((row) => row.label)).not.toContain("Reset to builder");
    expect(locked.filter((row) => row.unavailable).map((row) => row.label)).toEqual([
      "planner",
      "builder",
      "reviewer",
      "Save as role…",
      "Make default",
      "Set default permissions…",
    ]);
    expect(locked.find((row) => row.label === "builder")).toMatchObject({
      description: null,
      title: "The workflow stage is running on planner",
    });
  });

  it("advertises each row's shortcut", () => {
    const rows = roleMenuOptions(roles, (id) => (id === null ? "" : ` (${id})`));
    const title = (label: string) => rows.find((row) => row.label === label)?.title;

    expect(title("fast")).toBe("fast (weavie.agent.toggleFastMode)");
    expect(title("ultracode")).toBe("ultracode");
    expect(title("Make default")).toBe("Make default (weavie.agent.makeDefault)");
  });

  it("previews independent defaults and only names a link confirmed by the host", () => {
    const defaults = {
      revision: 3,
      provider: "Test",
      summary: "Opus · High",
      setup: null,
      onSetup: false,
      link: null,
      permissions: [],
    };
    const rows = roleMenuOptions(state({ role: "builder", defaults }), () => "");
    expect(rows.find((row) => row.id === "default")).toMatchObject({
      label: "Make default",
      unavailable: false,
      detail: "Opus · High",
    });
    const linked = roleMenuOptions(
      state({ role: "builder", defaults: { ...defaults, link: "builder" } }),
      () => "",
    );
    expect(linked.find((row) => row.id === "default")?.label).toBe("Make builder the default");
    const saved = state({ defaults: { ...defaults, setup: defaults.summary, onSetup: true } });
    const starred = roleMenuOptions(saved, () => "").filter((row) => row.starred);
    expect(starred).toMatchObject([{ id: roleMenuValue(saved.roles), detail: "Opus · High" }]);
  });

  it("reads a row's id back as what it stands for", () => {
    expect(roleMenuPick("role:cheap")).toEqual({ kind: "role", role: "cheap" });
    expect(roleMenuPick("axis:fast-mode")).toEqual({ kind: "axis", axis: "fast-mode" });
    expect(roleMenuPick("default")).toEqual({ kind: "default" });
  });
});
