import { once } from "node:events";
import { createServer } from "node:http";
import { expect } from "@playwright/test";
import { test } from "./fixture";

test("an attention sound plays before the user has clicked the page", async ({ desktop }) => {
  // When a macOS CI machine's audio service is unhealthy, WebKit's play() never settles, allowed or not.
  test.skip(process.platform === "darwin", "macOS CI audio can leave play() pending forever");
  const played = Promise.withResolvers<string>();
  const server = createServer((req, res) => {
    res.setHeader("Access-Control-Allow-Origin", "*");
    res.end();
    played.resolve(new URL(req.url!, "http://localhost").searchParams.get("result")!);
  });
  server.listen(0, "127.0.0.1");
  await once(server, "listening");
  const origin = `http://127.0.0.1:${(server.address() as { port: number }).port}`;
  try {
    const app = await desktop(
      (workspace) => `
      if (self === top) {
        if (location.pathname === '/welcome.html') {
          window.__weaviePostMessage(JSON.stringify({
            scope: 'host', session: null, kind: 'event', requestId: null,
            feature: 'window', name: 'menu', error: null,
            payload: {action: 'open-recent', path: ${JSON.stringify(workspace)}}
          }));
        } else {
          const sound = '/sounds/weavie/sounds/turn-complete.wav';
          fetch(sound)
            .then(response => response.ok ? new Audio(sound).play() : Promise.reject({name: 'missing'}))
            .then(() => 'played', error => error.name)
            .then(result => fetch(${JSON.stringify(origin)} + '/?result=' + result));
        }
      }
    `,
    );
    // A machine with no audio device fails differently; only the autoplay refusal is the host's to prevent.
    expect(["NotAllowedError", "missing"]).not.toContain(
      await Promise.race([played.promise, app.exited]),
    );
  } finally {
    server.closeAllConnections();
    server.close();
  }
});
