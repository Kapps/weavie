import { execFileSync } from "node:child_process";
import { once } from "node:events";
import { createServer } from "node:http";
import { expect } from "@playwright/test";
import { test } from "./fixture";

test("welcome and workspace zoom the WebView and share its saved level", async ({ desktop }) => {
  const finished = Promise.withResolvers<string>();
  const embeddedPreview = Promise.withResolvers<void>();
  const resetPreview = Promise.withResolvers<void>();
  const server = createServer((req, res) => {
    if (req.url?.startsWith("/step/")) console.log(decodeURIComponent(req.url.slice(6)));
    else if (req.url === "/preview-focused") embeddedPreview.resolve();
    else if (req.url === "/preview-zoomed") resetPreview.resolve();
    else finished.resolve(decodeURIComponent(req.url!.slice(1)));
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
          press('0');
          await until(() => Math.abs(innerWidth - zoomed * 1.1) < 3);
          const normal = innerWidth;
          press('-');
          await until(() => Math.abs(innerWidth * 0.9 - normal) < 3);
          if (font !== getComputedStyle(document.documentElement).getPropertyValue('--font-content-size')) throw Error('Font preference changed');
          ${
            process.platform === "win32"
              ? `
            press('0');
            await until(() => Math.abs(innerWidth - normal) < 3);
            const frame = document.createElement('iframe');
            frame.srcdoc = '<input autofocus>';
            const loaded = new Promise(resolve => frame.onload = resolve);
            document.body.append(frame);
            await loaded;
            frame.contentDocument.querySelector('input').focus();
            await step('preview focus ' + (document.activeElement === frame));
            await finish('preview-focused');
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
    const sendKey = (keys: string): void => {
      execFileSync("powershell.exe", [
        "-NoProfile",
        "-Command",
        `$shell = New-Object -ComObject WScript.Shell
         if (-not $shell.AppActivate(${app.pid})) { throw 'Could not focus Weavie' }
         Add-Type -AssemblyName System.Windows.Forms
         [System.Windows.Forms.SendKeys]::SendWait('${keys}')`,
      ]);
    };
    if (process.platform === "win32") {
      const stopped = finished.promise.then((message) => {
        throw Error(message);
      });
      await Promise.race([embeddedPreview.promise, stopped, app.exited]);
      sendKey("^=");
      await Promise.race([resetPreview.promise, stopped, app.exited]);
      sendKey("^0");
    }
    expect(await Promise.race([finished.promise, app.exited])).toBe("passed");
  } finally {
    server.closeAllConnections();
    server.close();
  }
});
