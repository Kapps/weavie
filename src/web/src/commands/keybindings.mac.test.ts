import { afterAll, describe, expect, it, vi } from "vitest";
import { setContext } from "./context";
import type { ResolvedKeybinding } from "./types";

const commandState = vi.hoisted(() => ({
  entries: [] as Array<{ catalogBackendId: string; binding: ResolvedKeybinding }>,
  run: vi.fn((_backendId: string, _command: string, _args?: unknown) => true),
}));

vi.mock("./registry", () => ({
  getActiveKeybindingEntries: () => commandState.entries,
  onCommandsChanged: () => () => {},
  runForKeybindingFromCatalog: commandState.run,
}));

// IS_MAC is read when the module loads, so the platform is stubbed before the import.
vi.stubGlobal("navigator", { platform: "MacIntel", userAgent: "Macintosh" });
const { installKeybindings } = await import("./keybindings");
afterAll(() => vi.unstubAllGlobals());

// What WebKit on macOS reports for a chord with Option: the composed character, with the physical key in `code`.
const press = (key: string, code: string, alt: boolean) => ({
  key,
  code,
  isComposing: false,
  defaultPrevented: false,
  ctrlKey: false,
  metaKey: true,
  shiftKey: false,
  altKey: alt,
  preventDefault: vi.fn(),
  stopPropagation: vi.fn(),
});

describe("keyboard resolver (macOS)", () => {
  it("matches an Option chord by its physical key, not the character Option composes", () => {
    setContext("modalOpen", false);
    commandState.entries = [
      { catalogBackendId: "local", binding: { key: "$mod+alt+c", command: "comment" } },
      { catalogBackendId: "local", binding: { key: "$mod+alt+[", command: "previous" } },
      { catalogBackendId: "local", binding: { key: "$mod+ç", command: "typed" } },
    ];
    let keydown: ((event: KeyboardEvent) => void) | undefined;
    vi.stubGlobal("window", {
      addEventListener: (
        type: string,
        handler: (event: KeyboardEvent) => void,
        options?: unknown,
      ) => {
        if (type === "keydown" && options !== undefined) keydown = handler;
      },
      removeEventListener: vi.fn(),
    });
    const dispose = installKeybindings();
    keydown?.(press("ç", "KeyC", true) as unknown as KeyboardEvent);
    keydown?.(press("“", "BracketLeft", true) as unknown as KeyboardEvent);
    // Without Option the character is the key, so a binding on a typed character still matches.
    keydown?.(press("ç", "Semicolon", false) as unknown as KeyboardEvent);
    expect(commandState.run.mock.calls.map((call) => call[1])).toEqual([
      "comment",
      "previous",
      "typed",
    ]);
    dispose();
  });
});
