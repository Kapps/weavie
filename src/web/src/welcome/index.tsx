import { Show } from "solid-js";
import { render } from "solid-js/web";
import { isBrowserHostedShell, log } from "../bridge";
import "../fonts";
import { DesktopUpdateControl } from "../chrome/DesktopUpdateControl";
import { isDesktopUpdateCommand, startDesktopUpdates } from "../chrome/desktop-update-store";
import { MachineDialogs } from "../chrome/machine-dialogs";
import { addMachine } from "../chrome/machines";
import { UpdateRestartPrompt } from "../chrome/UpdateRestartPrompt";
import { windowChrome } from "../chrome/window-state";
import { registerWindowZoomCommands } from "../chrome/window-zoom";
import { setContext } from "../commands/context";
import { installPageKeybindings, isWindowZoomCommand } from "../commands/keybindings";
import { setNotifySink } from "../notify/notify";
import { createToasts, Toasts } from "../notify/Toasts";
import "../notify/notify.css";
import { dismissSplash } from "../splash";
import { applyChromeTheme } from "../theme/controller";
import { ThemePicker } from "../theme/ThemePicker";
import { Welcome } from "./Welcome";
import { WelcomeBar } from "./WelcomeBar";
import "../fonts.css";
import "../styles.css";
import "../primitives.css";
import "../chrome/session-prompt.css";
import "../chrome/titlebar.css";
import "./welcome.css";

// Entry for welcome.html — the standalone empty-state window. The host injects recents as
// window.__WEAVIE_WELCOME__ before navigation; the view drives back through the host window feature.
const root = document.getElementById("root");
if (root === null) {
  throw new Error("missing #root");
}

// Forward uncaught errors to the host log — an embedded WebView has no easy devtools, so this is the only
// place a mount failure becomes visible.
window.addEventListener("error", (e) => {
  log("error", `window.error: ${e.message} @ ${e.filename}:${e.lineno}:${e.colno}`);
});

const messages = createToasts();
setNotifySink(messages.addToast, messages.dismissKeyed);
setContext("nativeShell", !isBrowserHostedShell());
registerWindowZoomCommands();
installPageKeybindings((id) => isWindowZoomCommand(id) || isDesktopUpdateCommand(id));
applyChromeTheme();
render(
  () => (
    <>
      <div class="welcome-window">
        <Show
          when={windowChrome()?.caption === "press" && windowChrome()}
          fallback={<DesktopUpdateControl />}
        >
          {(chrome) => <WelcomeBar chrome={chrome()} />}
        </Show>
        <Welcome />
      </div>
      <MachineDialogs add={addMachine} />
      <UpdateRestartPrompt />
      <ThemePicker />
      <Toasts
        toasts={messages.toasts()}
        onDismiss={messages.dismissToast}
        isLeaving={messages.isLeaving}
        onPause={messages.pauseToast}
        onResume={messages.resumeToast}
      />
    </>
  ),
  root,
);
startDesktopUpdates();
dismissSplash();
