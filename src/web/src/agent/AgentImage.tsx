import { createContext, useContext } from "solid-js";
import type { ClientSession } from "../bridge";
import { keyHint } from "../commands/key-hint";
import { CommandIds } from "../commands/types";
import { openEmbedZoom } from "../editor/preview/embed-zoom";

export type PresentAgentImage = (
  image: HTMLImageElement,
  link: HTMLAnchorElement | null,
) => HTMLElement;

export const AgentImagePresentation = createContext<PresentAgentImage>((image) => image);

/** An authored Markdown link keeps its own keyboard and modified-click navigation. */
export function viewableImage(
  session: ClientSession,
  image: HTMLImageElement,
  link: HTMLAnchorElement | null,
): HTMLElement {
  const control: HTMLElement = link === null ? document.createElement("button") : image;
  if (control instanceof HTMLButtonElement) {
    control.type = "button";
    control.setAttribute("aria-haspopup", "dialog");
    control.append(image);
  }
  image.dataset.agentZoomImage = "";
  control.classList.add("agent-image-zoom");
  const label = (): void => {
    control.title = `View Agent Image${keyHint(CommandIds.viewAgentImage)}`;
  };
  label();
  control.addEventListener("pointerenter", label);
  control.addEventListener("focus", label);
  control.onclick = (event) => {
    if (link && (event.ctrlKey || event.metaKey || event.altKey || event.shiftKey)) return;
    event.preventDefault();
    event.stopPropagation();
    (link ?? control).focus({ preventScroll: true });
    openEmbedZoom(session, [image], 0);
  };
  return control;
}

export function AgentImage(props: { src: string; alt: string; class?: string }): HTMLElement {
  const image = (<img src={props.src} alt={props.alt} class={props.class} />) as HTMLImageElement;
  const presentImage = useContext(AgentImagePresentation);
  return presentImage(image, null);
}
