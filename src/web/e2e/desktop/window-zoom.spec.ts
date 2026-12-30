import { once } from "node:events";
import { createServer } from "node:http";
import { expect } from "@playwright/test";
import { test } from "./fixture";
import { windowEvent, withServer } from "./page";
import { clickWindowCenter, sendControlChord } from "./windows-input";

test("welcome and workspace zoom the WebView and share its saved level", async ({ desktop }) => {
  const finished = Promise.withResolvers<string>();
  const embeddedPreview = Promise.withResolvers<void>();
  const focused = Promise.withResolvers<void>();
  const resetPreview = Promise.withResolvers<void>();
  const server = createServer((req, res) => {
    const path = decodeURIComponent(req.url ?? "");
    console.log(path);
    if (path === "/preview-ready") embeddedPreview.resolve();
    else if (path === "/preview-focused") focused.resolve();
    else if (path === "/preview-zoomed") resetPreview.resolve();
    else if (!path.startsWith("/step/")) finished.resolve(path.slice(1));
    res.writeHead(200, { "Access-Control-Allow-Origin": "*" }).end();
  });
  server.listen(0, "127.0.0.1");
  await once(server, "listening");
  const origin = `http://127.0.0.1:${(server.address() as { port: number }).port}`;
  try {
    const app = await desktop(
      () => `
      if (self === top) addEventListener('load', async () => {
        const finish = message => fetch(${JSON.stringify(origin)} + '/' + encodeURIComponent(message));
        const step = label => fetch(${JSON.stringify(origin)} + '/step/' +
          encodeURIComponent(location.pathname + ' ' + label + ' at ' + innerWidth + ' CSS px'));
        addEventListener('resize', () => step('resize'));
        const until = async test => { while (!test()) await new Promise(resolve => setTimeout(resolve, 20)); };
        const press = key => {
          void step('press ' + key);
          const mac = /Mac/.test(navigator.platform);
          const event = new KeyboardEvent('keydown', { key, ctrlKey: !mac, metaKey: mac, bubbles: true, cancelable: true });
          if (document.dispatchEvent(event)) throw Error('Unhandled zoom shortcut ' + key);
        };
        try {
          if (location.pathname === '/welcome.html') {
            await until(() => document.querySelectorAll('.welcome-row').length === 2);
            const width = innerWidth;
            press('=');
            await until(() => Math.abs(innerWidth * 1.1 - width) < 3);
            document.querySelectorAll('.welcome-row')[1].click();
            return;
          }
          await until(() => document.querySelector('.editor[data-ready="true"]') && !document.querySelector('#splash'));
          const zoomed = innerWidth;
          const font = getComputedStyle(document.documentElement).getPropertyValue('--font-content-size');
          document.querySelector('.pane-fullscreen').click();
          const checkAlignment = async () => {
            // Measure after the WebView has laid out and painted the new zoom level.
            await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
            const center = selector => {
              const box = document.querySelector(selector).getBoundingClientRect();
              return box.left + box.width / 2;
            };
            const column = center('.pane-area.fullscreen > .layout-root');
            if (Math.abs(column - innerWidth / 2) > 1) throw Error('Reading center ' + column + ', window center ' + innerWidth / 2);
            if (/Mac/.test(navigator.platform) && Math.abs(column - center('.tb-omnibar')) > 1) throw Error('Search off center');
          };
          await checkAlignment();
          press('0');
          await until(() => Math.abs(innerWidth - zoomed * 1.1) < 3);
          await checkAlignment();
          const normal = innerWidth;
          press('-');
          await until(() => Math.abs(innerWidth * 0.9 - normal) < 3);
          await checkAlignment();
          if (font !== getComputedStyle(document.documentElement).getPropertyValue('--font-content-size')) throw Error('Font preference changed');
          ${
            process.platform === "win32"
              ? `
            press('0');
            await until(() => Math.abs(innerWidth - normal) < 3);
            const frame = document.createElement('iframe');
            frame.style.cssText = 'position:fixed;inset:0;width:100%;height:100%;z-index:9999;border:0';
            frame.srcdoc = '<input style="position:fixed;inset:0;width:100%;height:100%">';
            const loaded = new Promise(resolve => frame.onload = resolve);
            document.body.append(frame);
            await loaded;
            frame.contentDocument.addEventListener('click', event => {
              if (event.isTrusted && document.activeElement === frame) void finish('preview-focused');
            });
            frame.contentDocument.addEventListener('keydown', event => step('frame key ' + event.key + ' ctrl=' + event.ctrlKey));
            document.addEventListener('keydown', event => step('app key ' + event.key + ' ctrl=' + event.ctrlKey), true);
            await finish('preview-ready');
            await until(() => innerWidth < normal - 3);
            await finish('preview-zoomed');
            await until(() => Math.abs(innerWidth - normal) < 3);`
              : ""
          }
          await finish('passed');
        } catch (error) { await finish(String(error)); }
      });
    `,
    );
    if (process.platform === "win32") {
      const stopped = finished.promise.then((message) => {
        throw Error(message);
      });
      await Promise.race([embeddedPreview.promise, stopped, app.exited]);
      // A DOM focus() does not give the embedded WebView keyboard focus in the Windows desktop.
      clickWindowCenter(app.pid);
      await Promise.race([focused.promise, stopped, app.exited]);
      sendControlChord(app.pid, 0xbb);
      await Promise.race([resetPreview.promise, stopped, app.exited]);
      sendControlChord(app.pid, 0x30);
    }
    expect(await Promise.race([finished.promise, app.exited])).toBe("passed");
  } finally {
    server.closeAllConnections();
    server.close();
  }
});

test("an empty prompt has nothing to scroll sideways in an enlarged window", async ({
  desktop,
}) => {
  const answer = Promise.withResolvers<string>();
  await withServer(
    (req, res) => {
      answer.resolve(req.url!);
      res.end();
    },
    async (origin) => {
      const app = await desktop(
        (workspace) => `
        if (self === top) addEventListener('load', async () => {
          const until = async test => { while (!test()) await new Promise(resolve => setTimeout(resolve, 20)); };
          if (location.pathname === '/welcome.html') {
            ${windowEvent("menu", `{action: 'open-recent', key: ${JSON.stringify(workspace)}}`)}
            return;
          }
          await until(() => document.querySelector('.session-rail-add') && !document.querySelector('#splash'));
          const normal = innerWidth;
          const mac = /Mac/.test(navigator.platform);
          document.dispatchEvent(new KeyboardEvent('keydown', { key: '=', ctrlKey: !mac, metaKey: mac, bubbles: true }));
          await until(() => Math.abs(innerWidth * 1.1 - normal) < 3);
          document.querySelector('.session-rail-add').click();
          const prompt = () => document.querySelector('.session-composer-prompt > textarea');
          await until(() => prompt()?.clientWidth > 0);
          prompt().scrollLeft = 1000;
          await fetch(${JSON.stringify(origin)} + '/scrolled-' + prompt().scrollLeft);
        });
      `,
      );
      expect(await Promise.race([answer.promise, app.exited])).toBe("/scrolled-0");
    },
  );
});
