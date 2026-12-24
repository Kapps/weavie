import { once } from "node:events";
import { mkdirSync } from "node:fs";
import { createServer, type RequestListener } from "node:http";
import { join } from "node:path";
import { expect } from "@playwright/test";
import { test } from "./fixture";

// Runs `body` against a loopback server that answers the app's pages.
async function withServer(
  answer: RequestListener,
  body: (origin: string) => Promise<void>,
): Promise<void> {
  const server = createServer((req, res) => {
    res.setHeader("Access-Control-Allow-Origin", "*");
    answer(req, res);
  });
  server.listen(0, "127.0.0.1");
  await once(server, "listening");
  try {
    await body(`http://127.0.0.1:${(server.address() as { port: number }).port}`);
  } finally {
    server.closeAllConnections();
    server.close();
  }
}

// Page code that sends the host a window event; `payload` is a page expression.
const windowEvent = (name: string, payload: string) => `
  window.__weaviePostMessage(JSON.stringify({
    scope: 'host', session: null, kind: 'event', requestId: null,
    feature: 'window', name: '${name}', error: null, payload: ${payload}
  }));
`;

for (const stage of ["welcome", "workspace"]) {
  test(`desktop shuts down cleanly from ${stage}`, async ({ desktop }) => {
    const ready = Promise.withResolvers<string>();
    await withServer(
      (req, res) => {
        res.end();
        ready.resolve(req.url!);
      },
      async (origin) => {
        const app = await desktop(
          (workspace) => `
          if (self === top) {
            if (location.pathname === '/welcome.html' && ${JSON.stringify(stage)} === 'workspace') {
              ${windowEvent("menu", `{action: 'open-recent', path: ${JSON.stringify(workspace)}}`)}
            } else fetch(${JSON.stringify(origin)} + location.pathname);
          }
        `,
        );
        expect(await Promise.race([ready.promise, app.exited])).toBe(
          stage === "welcome" ? "/welcome.html" : "/index.html",
        );
      },
    );
  });
}

test("closing one of two windows hands focus back to the other", async ({ desktop }) => {
  test.skip(
    process.platform !== "win32",
    "Only Windows CI runs several windows in the foreground.",
  );
  const behind = Promise.withResolvers<void>();
  const front = Promise.withResolvers<string>();
  let opened = false;
  let folder = "";
  await withServer(
    async (req, res) => {
      if (req.url === "/behind") behind.resolve();
      else if (req.url === "/front") front.resolve("front");
      else if (opened) await behind.promise;
      else {
        // Only the first window is given a folder to open; the second closes itself once it has the focus.
        opened = true;
        res.write(folder);
      }
      res.end();
    },
    async (origin) => {
      const app = await desktop((workspace) => {
        folder = join(workspace, "..", "second");
        mkdirSync(folder);
        return `
        if (self === top) addEventListener('load', async () => {
          if (location.pathname === '/welcome.html') {
            ${windowEvent("menu", `{action: 'open-recent', path: ${JSON.stringify(workspace)}}`)}
            return;
          }
          const ask = async path => (await fetch(${JSON.stringify(origin)} + path)).text();
          const until = async selector => {
            while (!document.querySelector(selector)) await new Promise(resolve => setTimeout(resolve, 20));
          };
          await until('.titlebar:not(.blurred)');
          const folder = await ask('/window');
          if (!folder) {
            ${windowEvent("control", "{action: 'close'}")}
            return;
          }
          ${windowEvent("menu", "{action: 'open-recent', path: folder}")}
          await until('.titlebar.blurred');
          await ask('/behind');
          await until('.titlebar:not(.blurred)');
          await ask('/front');
        });
      `;
      });
      expect(await Promise.race([front.promise, app.exited])).toBe("front");
    },
  );
});
