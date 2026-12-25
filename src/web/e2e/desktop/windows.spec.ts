import { execFileSync } from "node:child_process";
import { mkdirSync } from "node:fs";
import { createServer, type ServerResponse } from "node:http";
import { join } from "node:path";
import { expect } from "@playwright/test";
import { test } from "./fixture";

test.use({ desktopDocument: "bridge" });

test("every folder opens in a window of its own", async ({ desktop }) => {
  // The first window asks which folder to open next, and each request waits for the test's answer.
  const loads: Array<() => void> = [];
  const asked: ServerResponse[] = [];
  let opened = 0;
  const server = createServer((req, res) => {
    res.setHeader("Access-Control-Allow-Origin", "*");
    if (req.url === "/loaded") {
      res.end(String(++opened));
      for (const load of loads.splice(0)) load();
    } else asked.push(res);
  });
  await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
  const origin = `http://127.0.0.1:${(server.address() as { port: number }).port}`;
  try {
    const app = await desktop(
      (workspace) => `
      if (self === top) addEventListener('load', async () => {
        const ask = async path => (await fetch(${JSON.stringify(origin)} + path)).text();
        const open = path => window.__weaviePostMessage(JSON.stringify({
          scope: 'host', session: null, kind: 'event', requestId: null, feature: 'window', name: 'menu', error: null,
          payload: { action: 'open-recent', path }
        }));
        if (location.pathname === '/welcome.html') return open(${JSON.stringify(workspace)});
        if (await ask('/loaded') !== '1') return;
        for (;;) open(await ask('/next'));
      });
    `,
    );
    const windows = async (count: number) => {
      while (opened < count)
        await Promise.race([new Promise<void>((resolve) => loads.push(resolve)), app.exited]);
    };
    const folder = (name: string) => {
      const path = join(app.workspace, "..", name);
      mkdirSync(path);
      return path;
    };
    const openFromFirstWindow = async (path: string) => {
      await expect.poll(() => asked.length).toBe(1);
      asked.pop()!.end(path);
    };

    await windows(1);
    const second = folder("second");
    await openFromFirstWindow(second);
    await windows(2);
    // The first window is still there to open another.
    await openFromFirstWindow(folder("third"));
    await windows(3);

    if (process.platform === "linux") {
      const visible = () =>
        execFileSync("xdotool", ["search", "--onlyvisible", "--name", " — weavie$"], {
          encoding: "utf8",
        })
          .trim()
          .split("\n").length;
      // A launch hands itself to the running app, which has shown the window by the time the launch exits.
      await app.launch(folder("fourth"));
      expect(visible()).toBe(4);
      await windows(4);
      await app.launch(second);
      await app.launch();
      expect(visible()).toBe(4);
    }
  } finally {
    server.closeAllConnections();
    server.close();
  }
});
