import { execFileSync } from "node:child_process";
import { once } from "node:events";
import { readFileSync } from "node:fs";
import { createServer, type RequestListener } from "node:http";
import { expect, type TestInfo } from "@playwright/test";

// Runs `body` against a loopback server that answers the app's pages.
export async function withServer(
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
export const windowEvent = (name: string, payload: string) => `
  window.__weaviePostMessage(JSON.stringify({
    scope: 'host', session: null, kind: 'event', requestId: null,
    feature: 'window', name: '${name}', error: null, payload: ${payload}
  }));
`;

/**
 * The pixels a Linux app has painted below a strip of `color`, three bytes each, read through X once the strip is
 * on screen. A page that recolours its strip with each change gets the screen that holds the change.
 */
export async function paintedBelow(color: string, info: TestInfo): Promise<Buffer> {
  const strip = Buffer.from(color.repeat(100), "hex");
  const path = info.outputPath(`${color}.ppm`);
  let screen = Buffer.alloc(0);
  const stripAt = () => {
    execFileSync("scrot", ["--overwrite", path]);
    screen = readFileSync(path);
    return screen.lastIndexOf(strip);
  };
  await expect.poll(stripAt, { timeout: info.timeout }).toBeGreaterThan(0);
  return screen.subarray(screen.lastIndexOf(strip) + strip.length);
}
