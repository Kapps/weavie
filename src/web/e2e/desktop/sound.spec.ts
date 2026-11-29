import { once } from "node:events";
import { createServer } from "node:http";
import { expect } from "@playwright/test";
import { test } from "./fixture";

for (let run = 0; run < 50; run++)
  test(`an attention sound plays before the user has clicked the page ${run}`, async ({
    desktop,
  }) => {
    const stages: string[] = [];
    const t0 = Date.now();
    const played = Promise.withResolvers<string>();
    const server = createServer((req, res) => {
      res.setHeader("Access-Control-Allow-Origin", "*");
      res.end();
      const url = new URL(req.url!, "http://localhost");
      stages.push(`${Date.now() - t0}ms ${url.search}`);
      if (url.searchParams.has("result"))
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
          const stage = s => {
            const message = 'sound-stage ' + s + ' vis=' + document.visibilityState + ' focus=' + document.hasFocus();
            window.__weaviePostMessage(JSON.stringify({scope: 'host', session: null, kind: 'event', requestId: null, feature: 'diagnostics', name: 'log', error: null, payload: {level: 'info', message}}));
            return fetch(${JSON.stringify(origin)} + '/?stage=' + encodeURIComponent(message)).catch(e => window.__weaviePostMessage(JSON.stringify({scope: 'host', session: null, kind: 'event', requestId: null, feature: 'diagnostics', name: 'log', error: null, payload: {level: 'info', message: 'sound-stage report failed ' + e}})));
          };
          stage('script ' + location.href);
          let audio;
          setInterval(() => stage('tick ' + (audio ? 'ready=' + audio.readyState + ' net=' + audio.networkState + ' paused=' + audio.paused + ' t=' + audio.currentTime + ' err=' + (audio.error && audio.error.code) : 'no-audio')), 3000);
          fetch(sound)
            .then(response => {
              stage('fetched ' + response.status);
              if (!response.ok) return Promise.reject({name: 'missing'});
              audio = new Audio(sound);
              for (const e of ['loadstart','durationchange','loadedmetadata','loadeddata','canplay','canplaythrough','play','playing','suspend','stalled','waiting','error','abort','ended','emptied'])
                audio.addEventListener(e, () => stage('event ' + e));
              const p = audio.play();
              stage('play called');
              return p;
            })
            .then(() => 'played', error => error.name)
            .then(result => (stage('settled ' + result), result))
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
      console.log(`[sound ${run}]\n${stages.join("\n")}`);
      server.closeAllConnections();
      server.close();
    }
  });
