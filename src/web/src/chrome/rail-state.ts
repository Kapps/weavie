import { createSignal } from "solid-js";
import { hostConnection, LOCAL_BACKEND_ID, registerHomeFeature } from "../bridge";
import { homeHello } from "../messaging/host-connection";

// Chrome UI state the host persists (not localStorage): the backend this workspace last created a session on, and,
// shared by every workspace, the session panel's layout and the fullscreen column's and Quick Peek's widths.
// Setters update the local signal optimistically and tell the host, which echoes the canonical state back.
// Registered at module load, before main.tsx sends `ready`.

const [lastLocationSig, setLastLocationSig] = createSignal("local");
const [panelPinnedSig, setPanelPinnedSig] = createSignal(true);
const [panelWidthSig, setPanelWidthSig] = createSignal(300);
const [parkedCollapsedSig, setParkedCollapsedSig] = createSignal(true);
const [fullscreenWidthSig, setFullscreenWidthSig] = createSignal(1200);
const [peekWidthSig, setPeekWidthSig] = createSignal(0);

interface RailState {
  lastLocation: string;
  panelPinned: boolean;
  panelWidth: number;
  parkedCollapsed: boolean;
  fullscreenWidth: number;
  peekWidth: number;
}

function applyRailState(state: RailState): void {
  setLastLocationSig(state.lastLocation);
  setPanelPinnedSig(state.panelPinned);
  setPanelWidthSig(state.panelWidth);
  setParkedCollapsedSig(state.parkedCollapsed);
  setFullscreenWidthSig(state.fullscreenWidth);
  setPeekWidthSig(state.peekWidth);
}

registerHomeFeature((connection) => {
  const offHello = connection.onHello((hello) => applyRailState(homeHello(hello).rail));
  const offState = connection.host.feature("rail").on<RailState>("changed", applyRailState);
  return () => {
    offHello();
    offState();
  };
});

const publish = (name: string, payload: unknown): void => {
  hostConnection(LOCAL_BACKEND_ID)?.host.feature("rail").publish(name, payload);
};

/** The backend id this workspace's last session was created on (defaults to "local"). The caller validates it still exists. */
export const lastLocation = lastLocationSig;

/** Remember the backend a session was just created on (or an agent just added), for the next prompt. */
export function setLastLocation(backendId: string): void {
  setLastLocationSig(backendId);
  publish("setLastLocation", { location: backendId });
}

/** Whether the session panel is docked open in the rail's place (reactive). */
export const panelPinned = panelPinnedSig;

/** Dock or undock the session panel. */
export function setPanelPinned(pinned: boolean): void {
  setPanelPinnedSig(pinned);
  publish("setPanelPinned", { pinned });
}

/** The pinned session panel's width in CSS pixels (reactive). */
export const panelWidth = panelWidthSig;

/** Remember the pinned session panel's resized width. */
export function setPanelWidth(width: number): void {
  setPanelWidthSig(width);
  publish("setPanelWidth", { width });
}

/** Whether unloaded ("parked") sessions are folded away in the rail and the session panel (reactive). */
export const parkedCollapsed = parkedCollapsedSig;

/** Fold or unfold parked sessions. */
export function setParkedCollapsed(collapsed: boolean): void {
  setParkedCollapsedSig(collapsed);
  publish("setParkedCollapsed", { collapsed });
}

/** The fullscreen pane's centered column width in CSS pixels (reactive); 0 fills the pane area. */
export const fullscreenWidth = fullscreenWidthSig;

/** Remember the fullscreen column's dragged width. */
export function setFullscreenWidth(width: number): void {
  setFullscreenWidthSig(width);
  publish("setFullscreenWidth", { width });
}

/** Quick Peek's dragged width in CSS pixels (reactive); 0 opens it at its font-relative default. */
export const peekWidth = peekWidthSig;

/** Remember Quick Peek's dragged width. */
export function setPeekWidth(width: number): void {
  setPeekWidthSig(width);
  publish("setPeekWidth", { width });
}
