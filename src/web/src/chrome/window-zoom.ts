import { hostConnection, isBrowserHostedShell, LOCAL_BACKEND_ID } from "../bridge";
import { registerCommand } from "../commands/registry";
import { windowZoomCommands } from "../commands/types";

/** Native pages zoom through their own WebView. Browser tabs have their browser's zoom controls. */
export function registerWindowZoomCommands(): Array<() => void> {
  return Array.from(windowZoomCommands, (id) =>
    registerCommand(id, async () => {
      if (isBrowserHostedShell()) throw new Error("Use the browser’s page zoom controls.");
      const home = hostConnection(LOCAL_BACKEND_ID);
      if (home === undefined) throw new Error("The native window is disconnected.");
      await home.host.feature("window").request("zoom", id);
    }),
  );
}
