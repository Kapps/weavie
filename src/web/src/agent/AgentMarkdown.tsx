import { createEffect, type JSX, on, onCleanup, onMount, untrack, useContext } from "solid-js";
import type { ClientSession } from "../bridge";
import { findContentLinks } from "../content-links";
import { installContentNavigation } from "../content-navigation";
import { hydrateMermaid } from "../editor/preview/diagrams";
import { createMarkdownRenderer } from "../editor/preview/markdown-renderer";
import {
  hydrateMath,
  mathLoaded,
  mayHoldMath,
  onMathReady,
  wantMath,
} from "../editor/preview/math";
import { refLinkPrefixFor } from "../terminal/ref-link-store";
import { onPreviewThemeChanged } from "../theme/controller";
import { decorateAgentCodeBlocks, installAgentCodeCopy } from "./agent-code-copy";
import { hydrateAgentImages } from "./agent-images";
import { installAgentMermaid } from "./agent-mermaid";
import { installRegionSelect } from "./agent-region-select";
import { installTextSelection, replyExcerpt } from "./agent-reply-selection";
import { AgentRowContext } from "./agent-row-context";
import { conversationSelections, uploadAgentImage } from "./composer-store";
import { FindingMentions, installFindingMentions, linkFindingMentions } from "./finding-mentions";
import { hydrateGithubMedia } from "./github-media";
import { agentPaneModel } from "./pane-store";

/**
 * `agent` is model output, whose images the host loads; `github` is GitHub-authored prose, with GitHub's allowlisted
 * HTML and https images.
 */
export type MarkdownFlavor = "agent" | "github";

const renderers: Record<MarkdownFlavor, (content: string) => HTMLElement> = {
  agent: createMarkdownRenderer({
    html: "none",
    images: "hosted",
    allowMermaid: true,
    math: false,
    safeLinksOnly: true,
  }),
  github: createMarkdownRenderer({
    html: "github",
    images: "direct",
    allowMermaid: true,
    math: true,
    safeLinksOnly: true,
  }),
};

interface CachedMarkdown {
  content: string;
  includeRefs: boolean;
  math: boolean;
  template: HTMLElement;
}

const renderedMarkdown = new WeakMap<object, CachedMarkdown>();

export function AgentMarkdown(props: {
  /** Whether highlighting text or boxing a picture attaches it to the next prompt; only agent replies do. */
  attachable: boolean;
  cacheKey: object;
  content: string;
  flavor: MarkdownFlavor;
  renderMermaid: boolean;
  session: ClientSession | null;
}): JSX.Element {
  const row = useContext(AgentRowContext);
  let host: HTMLDivElement | undefined;
  const mentions = useContext(FindingMentions);
  const findings = () =>
    mentions && props.session !== null && props.flavor === "agent"
      ? agentPaneModel(props.session)?.findings()
      : undefined;
  let generation = 0;
  let unsubscribeTheme: (() => void) | undefined;
  let disposeMedia: (() => void) | undefined;

  const render = (): void => {
    disposeMedia?.();
    generation += 1;
    const currentGeneration = generation;
    const shouldHydrate = props.renderMermaid;
    const includeRefs = props.session !== null && refLinkPrefixFor(props.session) !== null;
    const rendered = renderCached(
      props.cacheKey,
      renderers[props.flavor],
      props.content,
      includeRefs,
    );
    const hasMermaid = rendered.querySelector("pre.mermaid-pending") !== null;
    if (hasMermaid && shouldHydrate && unsubscribeTheme === undefined) {
      unsubscribeTheme = onPreviewThemeChanged(render);
    } else if ((!hasMermaid || !shouldHydrate) && unsubscribeTheme !== undefined) {
      unsubscribeTheme();
      unsubscribeTheme = undefined;
    }
    host?.replaceChildren(...rendered.childNodes);
    const mentioned = untrack(findings);
    if (host !== undefined && mentioned !== undefined) linkFindingMentions(host, mentioned);
    if (host !== undefined && props.flavor === "github") {
      hydrateMath(host);
      wantMath(props.content);
    }
    disposeMedia =
      host === undefined || props.session === null
        ? undefined
        : props.flavor === "github"
          ? hydrateGithubMedia(host, props.session)
          : hydrateAgentImages(host, props.session);
    if (host !== undefined && hasMermaid && shouldHydrate) {
      void hydrateMermaid(host, () => currentGeneration === generation).then((blocks) => {
        if (currentGeneration === generation) {
          installAgentMermaid(blocks);
        }
      });
    }
  };

  createEffect(render);
  // A finding pinned or gone changes only the mentions, never the rendered prose around them.
  createEffect(
    on(
      findings,
      (now) => {
        if (host !== undefined && now !== undefined) linkFindingMentions(host, now);
      },
      { defer: true },
    ),
  );
  onCleanup(() => {
    generation += 1;
    unsubscribeTheme?.();
    disposeMedia?.();
  });

  onMount(() => {
    if (props.flavor === "github") {
      // A block holding no maths keeps its nodes, and with them a playing video.
      onCleanup(
        onMathReady(() => {
          if (mayHoldMath(props.content)) render();
        }),
      );
    }
    if (host !== undefined) {
      onCleanup(
        installContentNavigation(
          host,
          () => props.session,
          () => null,
        ),
      );
      onCleanup(installAgentCodeCopy(host));
      const session = props.session;
      if (session !== null && mentions) onCleanup(installFindingMentions(host, session));
      if (props.attachable && session !== null) {
        onCleanup(
          installTextSelection(host, conversationSelections(session, undefined), replyExcerpt, row)
            .dispose,
        );
        onCleanup(installRegionSelect(host, (png) => uploadAgentImage(session, png)));
      }
    }
  });

  return <div class="agent-markdown" ref={host} />;
}

function renderCached(
  cacheKey: object,
  renderMarkdown: (content: string) => HTMLElement,
  content: string,
  includeRefs: boolean,
): HTMLElement {
  let cached = renderedMarkdown.get(cacheKey);
  const math = mathLoaded();
  if (
    cached === undefined ||
    cached.content !== content ||
    cached.includeRefs !== includeRefs ||
    cached.math !== math
  ) {
    const template = renderMarkdown(content);
    linkifyText(template, includeRefs);
    decorateAgentCodeBlocks(template);
    cached = { content, includeRefs, math, template };
    renderedMarkdown.set(cacheKey, cached);
  }
  return cached.template.cloneNode(true) as HTMLElement;
}

function linkifyText(root: HTMLElement, includeRefs: boolean): void {
  const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
  const nodes: Text[] = [];
  for (let node = walker.nextNode(); node !== null; node = walker.nextNode()) {
    // Linkify inline `code` spans (the idiomatic way to quote a path), but leave fenced `pre` blocks
    // literal — their highlight spans split paths across text nodes and code samples shouldn't auto-link.
    if (node instanceof Text && !node.parentElement?.closest("a, pre")) {
      nodes.push(node);
    }
  }

  for (const node of nodes) {
    const matches = findContentLinks(node.data, includeRefs);
    if (matches.length === 0) {
      continue;
    }

    const fragment = document.createDocumentFragment();
    let cursor = 0;
    for (const match of matches) {
      fragment.append(node.data.slice(cursor, match.start));
      const anchor = document.createElement("a");
      anchor.href = match.kind === "url" ? match.text : "#";
      anchor.dataset.agentKind = match.kind;
      anchor.dataset.agentTarget = match.text;
      anchor.textContent = match.text;
      fragment.append(anchor);
      cursor = match.end;
    }
    fragment.append(node.data.slice(cursor));
    node.replaceWith(fragment);
  }
}
