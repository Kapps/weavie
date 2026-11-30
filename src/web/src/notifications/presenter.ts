// OS-facing presentation for session attention: the Web Notification API in browser-hosted Weavie and
// the local shell's native notification channel in desktop Weavie. See docs/specs/session-attention.md.

import { createEffect, createMemo, createRoot, onCleanup } from "solid-js";
import {
  type AttentionKindName,
  hostConnection,
  isBrowserHostedShell,
  LOCAL_BACKEND_ID,
  registerHomeFeature,
} from "../bridge";
import { windowFocused } from "../chrome/window-state";
import { dispatchCommand } from "../commands/registry";
import { CommandIds } from "../commands/types";
import type { MessageFeature } from "../messaging/message-bus";
import type { SessionAddress } from "../messaging/message-envelope";
import { notify } from "../notify/notify";

/** One attention event with the rail identity the notification names and focuses. */
export interface AttentionEvent {
  backendId: string;
  slot: string;
  incarnation: string;
  label: string;
  kind: AttentionKindName;
  body: string;
}

type NativePermission = "unavailable" | "notDetermined" | "granted" | "denied";

// The permission toast fires once per page load and PERSISTS (action toasts never auto-dismiss) — it's
// raised while the user is away, so it must still be there when they come back. A denied prompt is
// remembered by the browser itself; an explicit dismissal holds for the page's lifetime.
let permissionPrompted = false;
let nativeNotification: AttentionEvent | undefined;
const browserNotificationKey = "weavie.away-notification";
const browserVisitKey = "weavie.last-notification-visit";

/** Raises the OS notification for an attention event through the browser or native shell. */
export function presentOsNotification(event: AttentionEvent): void {
  if (!isBrowserHostedShell()) {
    if (nativeNotification === undefined) {
      nativeNotification = event;
      void presentNativeNotification(event);
    }
    return;
  }

  if (Notification.permission === "granted") {
    void presentBrowserNotification(event).catch(reportOsFailure);
    return;
  }

  if (Notification.permission === "default") {
    promptForPermission(() => Notification.requestPermission());
  }
}

function promptForPermission(request: () => Promise<unknown>): void {
  if (permissionPrompted) {
    return;
  }
  permissionPrompted = true;
  notify(
    "info",
    "Weavie can notify you when a session needs attention while you're away.",
    "attention-os-permission",
    { label: "Enable", run: () => void request().catch(reportOsFailure) },
  );
}

async function presentBrowserNotification(event: AttentionEvent): Promise<void> {
  const visit = localStorage.getItem(browserVisitKey);
  await navigator.locks.request(browserNotificationKey, { ifAvailable: true }, (lock) => {
    if (!lock || windowFocused() || localStorage.getItem(browserVisitKey) !== visit) {
      return;
    }
    const absence = visit ?? "initial";
    if (localStorage.getItem(browserNotificationKey) !== absence) {
      show(event);
      localStorage.setItem(browserNotificationKey, absence);
    }
  });
}

function show(event: AttentionEvent): void {
  const notification = new Notification(event.label, {
    body: event.body,
    // A new absence can alert again even if the old notification is still in the tray.
    tag: `${event.backendId}:${event.slot}`,
    silent: true,
    renotify: true,
  } as NotificationOptions);
  notification.onclick = () => {
    window.focus();
    focusSession(event.backendId, { slot: event.slot, incarnation: event.incarnation });
    notification.close();
  };
}

async function presentNativeNotification(event: AttentionEvent): Promise<void> {
  try {
    const feature = hostConnection(LOCAL_BACKEND_ID)?.host.feature("notifications");
    if (feature === undefined) {
      throw new Error("The local notification channel is not connected.");
    }
    const { permission } = await feature.request<{ permission: NativePermission }>(
      "permission",
      {},
    );
    if (nativeNotification !== event) {
      return;
    }
    if (permission === "granted") {
      // A lost show reply can follow a delivered banner. Only a pre-delivery failure releases the slot.
      await showNativeNotification(feature, event).catch(reportOsFailure);
      return;
    }
    if (permission === "unavailable") {
      throw new Error("This desktop session has no native notification service.");
    }
    if (permission === "notDetermined") {
      promptForPermission(() => feature.request("requestPermission", {}));
    }
  } catch (error) {
    reportOsFailure(error);
  }
  if (nativeNotification === event) {
    nativeNotification = undefined;
  }
}

async function showNativeNotification(
  feature: MessageFeature,
  event: AttentionEvent,
): Promise<void> {
  await feature.request<
    { shown: boolean },
    { backendId: string; address: SessionAddress; label: string; kind: AttentionKindName }
  >("show", {
    backendId: event.backendId,
    address: { slot: event.slot, incarnation: event.incarnation },
    label: event.label,
    kind: event.kind,
  });
}

function reportOsFailure(error: unknown): void {
  const channel = isBrowserHostedShell() ? "browser" : "native";
  const detail = error instanceof Error ? error.message : String(error);
  notify("error", `Couldn't show ${channel} notifications: ${detail}`, "attention-os-error");
}

function focusSession(backendId: string, address: SessionAddress): void {
  void dispatchCommand(CommandIds.focusSession, {
    id: address.slot,
    backendId,
    incarnation: address.incarnation,
  });
}

registerHomeFeature((connection) => {
  return connection.host
    .feature("notifications")
    .on<{ backendId: string; address: SessionAddress }>("activated", ({ backendId, address }) => {
      focusSession(backendId, address);
    });
});

// ——— Tab-title badge: ● while any session wants attention and the window is unfocused ———

const baseTitle = document.title;

/** Marks the tab title with ● (set on an unfocused attention event; cleared when the window regains focus). */
export function setTitleBadge(on: boolean): void {
  document.title = on ? `● ${baseTitle}` : baseTitle;
}

createRoot(() => {
  const focused = createMemo(windowFocused);
  createEffect(() => {
    if (focused()) {
      nativeNotification = undefined;
      setTitleBadge(false);
      if (isBrowserHostedShell() && window.isSecureContext) {
        const blurred = new Promise<void>((resolve) => onCleanup(resolve));
        void holdBrowserFocus(blurred).catch(reportOsFailure);
      }
    }
  });
});

async function holdBrowserFocus(blurred: Promise<void>): Promise<void> {
  // Pending deliveries in every tab belong to the visit that preceded this focus event.
  localStorage.setItem(browserVisitKey, crypto.randomUUID());
  await navigator.locks.request(browserNotificationKey, { mode: "shared" }, () => blurred);
}
