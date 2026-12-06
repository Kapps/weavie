import { type ClientSession, isSelected } from "../bridge";
import { openEmbedZoom } from "../editor/preview/embed-zoom";
import { notify } from "../notify/notify";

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

export async function viewAgentImage(session: ClientSession | null): Promise<boolean> {
  if (session === null || !isSelected(session)) return false;
  const images = await visibleImages();
  if (!isSelected(session)) return false;
  const target =
    images.find((image) => image.closest("button, a") === document.activeElement) ?? images.at(-1);
  if (target === undefined) {
    notify("info", "No image is visible in the agent pane.", "agent-image");
    return false;
  }
  openEmbedZoom(session, [target], 0);
  return true;
}
