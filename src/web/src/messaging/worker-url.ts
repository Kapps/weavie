/**
 * A workspace server's address: its root, with the token as a query when the page isn't served by it. It is relative
 * for the page's own server, because a runner serves each workspace under a path of its one address.
 */
export type BackendAddress = string;

/** The address of the server that served this page. */
export const OWN_ADDRESS: BackendAddress = "./";

/** `route` (without a leading slash) on the workspace server at `address`. */
export function workerUrl(address: BackendAddress, route: string): URL {
  const root = new URL(address, window.location.href);
  const url = new URL(route, root);
  url.search = root.search;
  return url;
}

/** The WebSocket of the workspace server at `address`. */
export function bridgeUrl(address: BackendAddress): string {
  const url = workerUrl(address, "weavie-bridge");
  url.protocol = url.protocol === "https:" ? "wss:" : "ws:";
  return url.href;
}
