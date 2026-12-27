import { once } from "node:events";
import { createServer, type RequestListener } from "node:http";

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
