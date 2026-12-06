import { createContext, useContext } from "solid-js";
import { type ClientSession, isSelected } from "../bridge";
import { keyHint } from "../commands/key-hint";
import { CommandIds } from "../commands/types";
import { openEmbedZoom } from "../editor/preview/embed-zoom";
import { notify } from "../notify/notify";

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

/** Snapshot browser clipping on demand, including scroll containers within the pane. */
function visibleImages(): Promise<HTMLImageElement[]> {
  const images = document.querySelectorAll<HTMLImageElement>(
    ".agent-surface img[data-agent-zoom-image]",
  );
  if (images.length === 0) return Promise.resolve([]);
  return new Promise((resolve) => {
    const observer = new IntersectionObserver((entries) => {
      observer.disconnect();
      resolve(
        entries.flatMap(({ target, intersectionRect }) =>
          target instanceof HTMLImageElement &&
          intersectionRect.width > 0 &&
          intersectionRect.height > 0 &&
          target.isConnected &&
          target.naturalWidth > 0 &&
          !target.closest("[inert]") &&
          target.checkVisibility({ visibilityProperty: true, opacityProperty: true })
            ? [target]
            : [],
        ),
      );
    });
    for (const image of images) observer.observe(image);
  });
}

export async function viewAgentImage(session: ClientSession | null): Promise<void> {
  if (session === null || !isSelected(session)) return;
  const images = await visibleImages();
  if (!isSelected(session)) return;
  const target =
    images.find((image) => image.closest("button, a") === document.activeElement) ?? images.at(-1);
  if (target) openEmbedZoom(session, [target], 0);
  else notify("info", "No image is visible in the agent pane.", "agent-image");
}
