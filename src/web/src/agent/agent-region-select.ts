import { notify } from "../notify/notify";
import { cropPng } from "./agent-crop";
import { cropAgentImage, imageFrame } from "./agent-images";
import "./agent-region-select.css";

// The smallest drag, in CSS px, that counts as a box rather than a click.
const minimumBox = 8;

/**
 * Lets the user box a region of an image or diagram inside `host`; the region is cropped to a PNG at the
 * picture's own resolution and handed to `attach`.
 */
export function installRegionSelect(host: HTMLElement, attach: (png: Blob) => void): () => void {
  let dragged = false;
  const suppressDragClick = (event: MouseEvent): void => {
    if (event.detail > 0 && dragged) {
      event.preventDefault();
      event.stopImmediatePropagation();
    }
    dragged = false;
  };
  const onPointerDown = (event: PointerEvent): void => {
    dragged = false;
    const target = (event.target as Element | null)?.closest<HTMLImageElement | SVGSVGElement>(
      "span.agent-image img, .agent-mermaid-block svg",
    );
    if (event.button !== 0 || target === null || target === undefined) return;
    event.preventDefault();
    // Measured now: a reply that re-renders during the drag replaces the element, but not its pixels.
    const bounds = target.getBoundingClientRect();
    const frame = target instanceof HTMLImageElement ? imageFrame(target) : null;
    const box = document.createElement("div");
    box.className = "agent-region-box";
    document.body.append(box);
    const start = { x: event.clientX, y: event.clientY };
    const rect = (x: number, y: number): DOMRect => {
      dragged ||= Math.max(Math.abs(x - start.x), Math.abs(y - start.y)) >= minimumBox;
      const left = Math.max(bounds.left, Math.min(start.x, x));
      const top = Math.max(bounds.top, Math.min(start.y, y));
      const right = Math.min(bounds.right, Math.max(start.x, x));
      const bottom = Math.min(bounds.bottom, Math.max(start.y, y));
      return new DOMRect(left, top, Math.max(0, right - left), Math.max(0, bottom - top));
    };
    const draw = (move: PointerEvent): void => {
      const area = rect(move.clientX, move.clientY);
      Object.assign(box.style, {
        left: `${area.left}px`,
        top: `${area.top}px`,
        width: `${area.width}px`,
        height: `${area.height}px`,
      });
    };
    const stop = (): void => {
      window.removeEventListener("pointermove", draw);
      window.removeEventListener("pointerup", finish);
      window.removeEventListener("pointercancel", stop);
      box.remove();
    };
    const finish = (up: PointerEvent): void => {
      stop();
      const area = rect(up.clientX, up.clientY);
      if (area.width < minimumBox || area.height < minimumBox) return;
      const png =
        target instanceof HTMLImageElement
          ? cropAgentImage(target, frame!, {
              x: area.left - bounds.left,
              y: area.top - bounds.top,
              width: area.width,
              height: area.height,
            })
          : cropDiagram(target, bounds, area);
      void png
        .then(attach)
        .catch((error: unknown) => notify("error", `Couldn't attach the region: ${String(error)}`));
    };
    window.addEventListener("pointermove", draw);
    window.addEventListener("pointerup", finish);
    // A touch that turns into a scroll cancels the pointer; the box goes with it.
    window.addEventListener("pointercancel", stop);
  };
  host.addEventListener("pointerdown", onPointerDown);
  host.addEventListener("click", suppressDragClick, true);
  return () => {
    host.removeEventListener("pointerdown", onPointerDown);
    host.removeEventListener("click", suppressDragClick, true);
  };
}

async function cropDiagram(svg: SVGSVGElement, bounds: DOMRect, area: DOMRect): Promise<Blob> {
  const image = await rasterize(svg, bounds);
  const scale = image.naturalWidth / bounds.width;
  return cropPng(image, {
    x: (area.left - bounds.left) * scale,
    y: (area.top - bounds.top) * scale,
    width: area.width * scale,
    height: area.height * scale,
  });
}

// A diagram is SVG drawn by the page; it becomes an image at twice its on-screen size so the crop stays legible.
async function rasterize(svg: SVGSVGElement, bounds: DOMRect): Promise<HTMLImageElement> {
  const copy = svg.cloneNode(true) as SVGSVGElement;
  copy.setAttribute("width", String(bounds.width * 2));
  copy.setAttribute("height", String(bounds.height * 2));
  copy.style.fontFamily = getComputedStyle(svg).fontFamily;
  copy.style.color = getComputedStyle(svg).color;
  const url = URL.createObjectURL(
    new Blob([new XMLSerializer().serializeToString(copy)], { type: "image/svg+xml" }),
  );
  try {
    const image = new Image();
    image.src = url;
    await image.decode();
    return image;
  } finally {
    URL.revokeObjectURL(url);
  }
}
