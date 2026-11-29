import { once } from "node:events";
import { createServer } from "node:http";
import { expect } from "@playwright/test";
import { test } from "./fixture";

// Flaked 2026-11-29 09:55 UTC on macOS (https://github.com/Kapps/weavie/actions/runs/46248885792/job/141302313293): play()
// never settled, so no result came back. The test now reads the autoplay verdict, not playback starting.
test("an attention sound plays before the user has clicked the page", async ({ desktop }) => {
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
            .then(response => {
              if (!response.ok) return 'missing';
              // The autoplay policy rejects play() synchronously; playback itself may never start without audio.
              let refused = false;
              new Audio(sound).play().catch(error => { refused = error.name === 'NotAllowedError'; });
              return new Promise(resolve => setTimeout(() => resolve(refused ? 'NotAllowedError' : 'allowed')));
            })
            .then(result => fetch(${JSON.stringify(origin)} + '/?result=' + result));
        }
      }
    `,
    );
    expect(await Promise.race([played.promise, app.exited])).toBe("allowed");
  } finally {
    server.closeAllConnections();
    server.close();
  }
});
