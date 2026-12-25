import { beforeEach, describe, expect, it, vi } from "vitest";
import { bridgeUrl, OWN_ADDRESS, workerUrl } from "./worker-url";

const REMOTE = "https://devbox:8443/w/2/?token=a%2Fb";

describe("addresses of a workspace a runner serves", () => {
  beforeEach(() =>
    vi.stubGlobal("window", { location: { href: "http://runner:8800/w/1/?session=s#x" } }),
  );

  it("keeps the page's own under the path it was served from", () => {
    expect(workerUrl(OWN_ADDRESS, "weavie-media/a.png").href).toBe(
      "http://runner:8800/w/1/weavie-media/a.png",
    );
    expect(bridgeUrl(OWN_ADDRESS)).toBe("ws://runner:8800/w/1/weavie-bridge");
  });

  it("carries another machine's path and token", () => {
    expect(workerUrl(REMOTE, "weavie-agent-history").href).toBe(
      "https://devbox:8443/w/2/weavie-agent-history?token=a%2Fb",
    );
    expect(bridgeUrl(REMOTE)).toBe("wss://devbox:8443/w/2/weavie-bridge?token=a%2Fb");
  });
});
