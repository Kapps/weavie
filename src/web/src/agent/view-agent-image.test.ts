import { afterEach, expect, it, vi } from "vitest";
import { type ClientSession, isSelected } from "../bridge";
import { notify } from "../notify/notify";
import { viewAgentImage } from "./view-agent-image";

vi.mock("../bridge", () => ({ isSelected: vi.fn() }));
vi.mock("../editor/preview/embed-zoom", () => ({ openEmbedZoom: vi.fn() }));
vi.mock("../notify/notify", () => ({ notify: vi.fn() }));

afterEach(() => vi.unstubAllGlobals());

it("declines quietly if the session changes while checking for visible images", async () => {
  vi.stubGlobal("document", { querySelectorAll: () => [] });
  vi.mocked(isSelected).mockReturnValue(true);
  const opening = viewAgentImage({} as ClientSession);
  vi.mocked(isSelected).mockReturnValue(false);

  await expect(opening).resolves.toBe(false);
  expect(notify).not.toHaveBeenCalled();
});
