import { expect, it, vi } from "vitest";

vi.mock("../bridge", () => ({ registerHomeFeature: () => () => {} }));
vi.stubGlobal("window", {});
const { machineHue } = await import("./machines");

it("gives each machine a steady hue of its own", () => {
  const hue = machineHue("alice");
  expect(hue).toBe(machineHue("alice"));
  expect(hue).toBeGreaterThanOrEqual(0);
  expect(hue).toBeLessThan(360);
  expect(hue).not.toBe(machineHue("bob"));
});
