import { type ClientSession, isSelected } from "../bridge";
import { keyHint } from "../commands/key-hint";
import { CommandIds } from "../commands/types";
import { openEmbedZoom } from "../editor/preview/embed-zoom";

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

export function AgentImage(props: {
  session: ClientSession | null;
  src: string;
  alt: string;
  class?: string;
}): HTMLElement {
  const image = (<img src={props.src} alt={props.alt} class={props.class} />) as HTMLImageElement;
  return props.session === null ? image : viewableImage(props.session, image, null);
}

/** Opens the focused image, or the last displayed image in the mounted agent pane. */
export function viewAgentImage(session: ClientSession | null): boolean {
  if (session === null || !isSelected(session)) return false;
  const images = Array.from(
    document.querySelectorAll<HTMLImageElement>(".agent-surface img[data-agent-zoom-image]"),
  );
  const target =
    images.find((image) => image.closest("button, a") === document.activeElement) ??
    images.findLast((image) => image.checkVisibility() && image.naturalWidth > 0);
  if (!target) return false;
  openEmbedZoom(session, [target], 0);
  return true;
}
