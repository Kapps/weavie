import { createSignal } from "solid-js";
import { registerHomeFeature } from "../bridge";
import { setContext } from "../commands/context";
import { basename } from "../editor/fs-path";
import { homeHello } from "../messaging/host-connection";
import { ownWorkspaces } from "./machines";

const [recentWorkspaces, setRecentWorkspaces] = createSignal<readonly RecentWorkspace[]>(
  window.__WEAVIE_SHELL__?.recents ?? [],
);
const [switchesWorkspaces, setSwitchesWorkspaces] = createSignal(false);

/** The workspaces to go back to (reactive). */
/** Whether this page can open its machine's other workspaces in its own place, as a page served by a runner can. */
export { recentWorkspaces, switchesWorkspaces };

/** The workspaces of the machine that serves this page, as entries to go back to. */
export async function loadOwnWorkspaces(
  signal: AbortSignal,
): Promise<(RecentWorkspace & { current: boolean })[]> {
  const known = await ownWorkspaces(signal);
  const entries = known.map(({ folder, path }) => ({
    key: folder,
    label: basename(folder),
    folder,
    machine: null,
    current: window.location.pathname.startsWith(path),
  }));
  setRecentWorkspaces(entries);
  return entries;
}

registerHomeFeature((connection) => {
  const offHello = connection.onHello((hello) => {
    const { switches } = homeHello(hello).workspace;
    setSwitchesWorkspaces(switches);
    if (switches) {
      setContext("opensFolders", true);
      loadOwnWorkspaces(new AbortController().signal).catch((error: unknown) =>
        connection.reportError(error),
      );
    }
  });
  const offChanged = connection.host
    .feature("recentWorkspaces")
    .on<{ recents: RecentWorkspace[] }>("changed", ({ recents }) => {
      setRecentWorkspaces(recents);
    });
  return () => {
    offHello();
    offChanged();
  };
});
