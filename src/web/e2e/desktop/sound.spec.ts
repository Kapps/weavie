import { once } from "node:events";
import { createServer } from "node:http";
import { expect } from "@playwright/test";
import { test } from "./fixture";

// Flake 2026-12-09 05:03 UTC (https://github.com/Kapps/weavie/actions/runs/48232047057, Linux): play() never
// settled, nor did the `play` event fire, once the audio sink stalled. Admission unpauses the element inside play()
// itself, so the page reads the verdict from `paused` before WebKit's media pipeline runs.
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
              if (!response.ok) return Promise.reject({name: 'missing'});
              const audio = new Audio(sound);
              const playing = audio.play();
              return audio.paused ? playing : 'played';
            })
            .then(() => 'played', error => error.name)
            .then(result => fetch(${JSON.stringify(origin)} + '/?result=' + result));
        }
      }
    `,
    );
    expect(await Promise.race([played.promise, app.exited])).toBe("played");
  } finally {
    server.closeAllConnections();
    server.close();
  }
});
