import { execFileSync } from "node:child_process";
import { mkdirSync } from "node:fs";
import { createServer, type ServerResponse } from "node:http";
import { join } from "node:path";
import { expect } from "@playwright/test";
import { test } from "./fixture";

test.use({ desktopDocument: "bridge" });

test("every folder has a window of its own until it is closed", async ({ desktop }) => {
  // Every window asks for a folder to open, and each request waits for the test's answer. No folder means close.
  const loads: Array<() => void> = [];
  const asked = new Map<string, ServerResponse>();
  let opened = 0;
  let homeOpens = "";
  let homeStays = false;
  const server = createServer((req, res) => {
    res.setHeader("Access-Control-Allow-Origin", "*");
    if (req.url === "/loaded") {
      res.end(String(++opened));
    } else if (req.url === "/home") {
      homeStays = homeOpens === "";
      res.end(homeOpens);
    } else {
      asked.set(req.url!, res);
      return;
    }
    for (const load of loads.splice(0)) load();
  });
  await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
  const origin = `http://127.0.0.1:${(server.address() as { port: number }).port}`;
  try {
    const app = await desktop((workspace) => {
      homeOpens = workspace;
      return `
      if (self === top) addEventListener('load', async () => {
        const ask = async path => (await fetch(${JSON.stringify(origin)} + path)).text();
        const send = (name, payload) => window.__weaviePostMessage(JSON.stringify({
          scope: 'host', session: null, kind: 'event', requestId: null, feature: 'window', name, error: null, payload
        }));
        const open = path => send('menu', { action: 'open-recent', path });
        if (location.pathname === '/welcome.html') {
          const path = await ask('/home');
          if (path) open(path);
          else if (${process.platform === "linux"}) send('control', { action: 'close' });
          return;
        }
        const next = '/' + await ask('/loaded');
        for (;;) {
          const path = await ask(next);
          path ? open(path) : send('menu', { action: 'close-window' });
        }
      });
    `;
    });
    const until = async (done: () => boolean) => {
      while (!done())
        await Promise.race([new Promise<void>((resolve) => loads.push(resolve)), app.exited]);
    };
    const windows = (count: number) => until(() => opened >= count);
    const folder = (name: string) => {
      const path = join(app.workspace, "..", name);
      mkdirSync(path);
      return path;
    };
    const answer = async (window: number, path: string) => {
      await expect.poll(() => asked.has(`/${window}`)).toBe(true);
      asked.get(`/${window}`)!.end(path);
      asked.delete(`/${window}`);
    };
    const visible = () =>
      execFileSync("xdotool", ["search", "--onlyvisible", "--name", " — weavie$"], {
        encoding: "utf8",
      })
        .trim()
        .split("\n").length;

    await windows(1);
    const second = folder("second");
    await answer(1, second);
    await windows(2);
    // The first window is still there to open another.
    await answer(1, folder("third"));
    await windows(3);

    if (process.platform === "linux") {
      // A launch hands itself to the running app, which has shown the window by the time the launch exits.
      await app.launch(folder("fourth"));
      expect(visible()).toBe(4);
      await windows(4);
      await app.launch(second);
      await app.launch();
      expect(visible()).toBe(4);
    }

    // Closing a window leaves the first one running. Only Linux shows when its folder is free for a new one.
    const reopened = opened + 1;
    await answer(2, "");
    if (process.platform === "linux") await expect.poll(visible).toBe(opened - 1);
    await answer(1, process.platform === "linux" ? second : folder("fifth"));
    await windows(reopened);

    // The last window closed shows the home screen. Only on Linux does its page draw the close button, which quits.
    homeOpens = "";
    for (let window = 1; window <= reopened; window++) if (window !== 2) await answer(window, "");
    await until(() => homeStays);
    if (process.platform === "linux")
      await expect(app.exited).rejects.toThrow("Desktop exited (0)");
  } finally {
    server.closeAllConnections();
    server.close();
  }
});
