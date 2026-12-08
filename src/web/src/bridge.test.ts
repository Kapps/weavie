import { expect, it, vi } from "vitest";

// The bridge reads the page's globals as it loads; this page has no host of its own.
const events = { addEventListener: () => {}, removeEventListener: () => {} };
vi.stubGlobal("window", { location: new URL("http://page.test/"), ...events });
vi.stubGlobal("document", events);
const {
  connectBackend,
  disconnectBackend,
  hostConnection,
  registerHomeFeature,
  registerHostFeature,
} = await import("./bridge");
const { LinkDroppedError } = await import("./messaging/message-bus");

it("installs a home feature only on the connection that serves the page", () => {
  const everyHost: string[] = [];
  const home: string[] = [];
  registerHostFeature((connection) => {
    everyHost.push(connection.id);
    return undefined;
  });
  registerHomeFeature((connection) => {
    home.push(connection.id);
    return undefined;
  });

  connectBackend("remote:devbox", "devbox", () => new Promise(() => {}));

  expect(everyHost).toContain("remote:devbox");
  expect(home).not.toContain("remote:devbox");
  disconnectBackend("remote:devbox");
});

it("fails a request made while the link is down as a dropped link", async () => {
  connectBackend("remote:devbox", "devbox", () => new Promise(() => {}));

  const request = hostConnection("remote:devbox")!.host.feature("spelling").request("check", {});

  await expect(request).rejects.toBeInstanceOf(LinkDroppedError);
  disconnectBackend("remote:devbox");
});
