// Whether this device animates: the `interface.motion` device setting over the OS reduced-motion preference.
// CSS reads `:root[data-motion="reduced"]`, never the media query, so the setting can override the OS.

import { deviceSetting } from "./device-settings";

interface Motion {
  motion: "system" | "full" | "reduced";
}

declare global {
  interface Window {
    /** The motion setting injected by the host before navigation; absent in plain-browser dev. */
    __WEAVIE_MOTION__?: Motion;
  }
}

const setting = deviceSetting<Motion>("motion", "__WEAVIE_MOTION__", window.__WEAVIE_MOTION__, {
  motion: "system",
});
const os = window.matchMedia("(prefers-reduced-motion: reduce)");

/** Whether animation is off on this device right now. */
export const reducedMotion = (): boolean => {
  const { motion } = setting.current();
  return motion === "system" ? os.matches : motion === "reduced";
};

const apply = (): void => {
  document.documentElement.dataset.motion = reducedMotion() ? "reduced" : "full";
};
apply();
setting.onChanged(apply);
os.addEventListener("change", apply);
