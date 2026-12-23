import type { LucideIcon } from "lucide-solid";
import { createRoot } from "solid-js";

const drawn = new Map<LucideIcon, SVGElement>();

/** An icon in its one-line box, for controls built outside a Solid component. */
export function iconElement(Icon: LucideIcon): HTMLElement {
  let svg = drawn.get(Icon);
  if (svg === undefined) {
    svg = createRoot((dispose) => {
      const icon = Icon({}) as SVGElement;
      dispose();
      return icon;
    });
    drawn.set(Icon, svg);
  }
  const box = document.createElement("span");
  box.className = "ui-icon";
  box.append(svg.cloneNode(true));
  return box;
}
