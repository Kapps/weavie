import { type ClientSession, mediaResourceUrl, sessionResourceUrl } from "../bridge";
import { samePath } from "../editor/fs-path";
import { fileIndexFor } from "../files/session-file-index";
import { createImageUrl, releaseImageUrl, retainImageUrl } from "../image-object-url";
import { createSessionOwnedResource } from "../messaging/session-owned-state";
import type { PresentAgentImage } from "./AgentImage";
import { AGENT_IMAGE_HEIGHT } from "./AgentPaneEstimate";
import { cropPng, type Rect, sourceRect } from "./agent-crop";

interface ImageLoad {
  bytes: Promise<Blob>;
  url: string | null;
}

interface SessionImages {
  loads: Map<string, ImageLoad>;
  off: () => void;
}

const failures = new WeakMap<HTMLElement, Map<string, string>>();
const loaded = createSessionOwnedResource<SessionImages>(
  (session) => {
    const loads = new Map<string, ImageLoad>();
    const off = session
      .feature("files")
      .on<{ changes: { path: string }[] }>("changed", ({ changes }) => {
        for (const [source, load] of loads) {
          const path = workspacePath(session, source);
          if (path === null || !changes.some((change) => samePath(change.path, path))) continue;
          if (load.url !== null) releaseImageUrl(load.url);
          loads.delete(source);
        }
      });
    return { loads, off };
  },
  (_session, { loads, off }) => {
    off();
    for (const load of loads.values()) {
      if (load.url !== null) releaseImageUrl(load.url);
    }
    loads.clear();
  },
);

/** Loads the `.agent-image` placeholders a hosted-image reply rendered; returns a function that stops it. */
export function hydrateAgentImages(
  root: HTMLElement,
  session: ClientSession,
  presentImage: PresentAgentImage,
): () => void {
  let live = true;
  const urls: string[] = [];
  const images = loaded.get(session);
  if (images === undefined) return () => {};
  let failed = failures.get(root);
  if (failed === undefined) {
    failed = new Map();
    failures.set(root, failed);
  }
  const seen = failed;
  for (const holder of root.querySelectorAll<HTMLElement>("span.agent-image[data-src]")) {
    holder.style.height = `${AGENT_IMAGE_HEIGHT}px`;
    const source = holder.dataset.src ?? "";
    const show = (url: string): void => {
      urls.push(url);
      const image = document.createElement("img");
      image.alt = holder.dataset.alt ?? "";
      image.src = url;
      holder.replaceChildren(presentImage(image, holder.closest("a")));
    };
    const cached = images.loads.get(source);
    if (cached?.url != null) {
      show(retainImageUrl(cached.url));
      continue;
    }
    const status = document.createElement("span");
    status.className = "agent-image-status";
    status.setAttribute("role", "status");
    status.textContent = "Loading image…";
    holder.replaceChildren(status);
    // Not an outcome to keep: the next render, once the root is known, loads it.
    if (!isRemote(source) && workspacePath(session, source) === null) {
      status.textContent = "Image unavailable: the workspace folder isn't known yet.";
      continue;
    }
    const reason = seen.get(source);
    if (reason !== undefined) {
      status.textContent = reason;
      continue;
    }
    const load = cached ?? { bytes: fetchImage(session, source), url: null };
    images.loads.set(source, load);
    load.bytes
      .then((blob) => {
        if (!live) return;
        // An invalidated in-flight read can still finish for the reply that requested those bytes.
        if (images.loads.get(source) !== load) {
          show(createImageUrl(blob));
          return;
        }
        load.url ??= createImageUrl(blob);
        show(retainImageUrl(load.url));
      })
      .catch((error: unknown) => {
        if (images.loads.get(source) === load) images.loads.delete(source);
        const message = `Image unavailable: ${error instanceof Error ? error.message : String(error)}`;
        seen.set(source, message);
        if (live) status.textContent = message;
      });
  }
  return () => {
    live = false;
    for (const url of urls) releaseImageUrl(url);
  };
}

/** How a loaded agent image is drawn in its frame, measured while it is on screen. */
export interface ImageFrame {
  width: number;
  height: number;
  position: { x: number; y: number };
}

export function imageFrame(image: HTMLImageElement): ImageFrame {
  const [x = 50, y = 50] = getComputedStyle(image).objectPosition.split(" ").map(Number.parseFloat);
  return {
    width: image.clientWidth,
    height: image.clientHeight,
    position: { x: x / 100, y: y / 100 },
  };
}

/**
 * Crops `region`, in `frame`'s CSS pixels, out of a loaded agent image. The frame is measured when the gesture
 * starts, so a reply re-rendering mid-drag can't change it; a same-origin URL never taints the canvas.
 */
export function cropAgentImage(
  image: HTMLImageElement,
  frame: ImageFrame,
  region: Rect,
): Promise<Blob> {
  const area = sourceRect(
    frame,
    { width: image.naturalWidth, height: image.naturalHeight },
    frame.position,
    region,
  );
  return area === null
    ? Promise.reject(new Error("The box is outside the image."))
    : cropPng(image, area);
}

async function fetchImage(session: ClientSession, source: string): Promise<Blob> {
  const response = await fetch(imageUrl(session, source));
  if (!response.ok) {
    throw new Error((await response.text()).trim() || `the host answered ${response.status}.`);
  }
  return response.blob();
}

// A URL with a scheme goes to the host, which loads only https images; anything else is a workspace path.
function imageUrl(session: ClientSession, source: string): string {
  const path = workspacePath(session, source);
  if (path === null) {
    const url = sessionResourceUrl(session, "/weavie-agent-image");
    url.searchParams.set("url", source);
    return url.toString();
  }
  const media = mediaResourceUrl(session, path, 0);
  if (media === null) throw new Error("the session's media origin is unavailable.");
  return media;
}

function isRemote(source: string): boolean {
  return /^[A-Za-z][A-Za-z\d+.-]*:/.test(source) && !/^[A-Za-z]:[\\/]/.test(source);
}

// The absolute workspace path a source names, or null for a remote address or before the root is known.
function workspacePath(session: ClientSession, source: string): string | null {
  if (isRemote(source)) return null;
  const path = decodeURIComponent(source);
  if (/^([\\/]|[A-Za-z]:[\\/])/.test(path)) return path;
  const root = fileIndexFor(session).root;
  return root === null ? null : `${root}/${path.replace(/^\.\//, "")}`;
}
