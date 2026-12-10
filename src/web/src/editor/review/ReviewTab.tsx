import type { JSX } from "solid-js";
import type { EditorController } from "../editor-controller";
import type { EditorHost } from "../editor-host";
import type { TabOwner } from "../tab-owner";
import type { UnifiedReviewSurface } from "./review-surface";
import UnifiedReview from "./UnifiedReview";

/** The review owns its section models; navigation and persistence belong to its tab. */
export default function ReviewTab(props: {
  tab: TabOwner;
  controller: EditorController;
  host: EditorHost;
}): JSX.Element {
  const { tab, controller } = props;
  const overview = () => controller.review.overviewFor(tab.session);
  const bind = (surface: UnifiedReviewSurface): (() => void) => {
    const unregister = tab.mount(surface);
    return () => {
      controller.captureTab(tab);
      unregister();
    };
  };
  return (
    <UnifiedReview
      tab={tab}
      session={tab.session}
      scope={controller.review.scope}
      overview={overview}
      changed={() => controller.captureTab(tab)}
      bindSurface={bind}
      clear={props.host.clear}
      onFileCollapsed={controller.review.setFileCollapsed}
      onSectionCollapsed={controller.review.setSectionCollapsed}
      onRevealContext={controller.review.revealFileContext}
      onSetTests={controller.review.setFileTests}
      onScrolled={controller.review.noteScroll}
      onShowChapter={controller.review.showChapter}
      onKeepChapter={controller.review.keepChapter}
      configureDiff={controller.review.configureDiff}
      createCopyScope={() => props.host.createFileModelScope(tab.session)}
    />
  );
}
