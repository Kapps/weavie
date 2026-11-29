import { createEffect, type JSX, onCleanup, onMount, untrack } from "solid-js";
import type { ClientSession } from "../bridge";
import { findContentLinks } from "../content-links";
import { installContentNavigation } from "../content-navigation";
import { hydrateMermaid } from "../editor/preview/diagrams";
import { createMarkdownRenderer } from "../editor/preview/markdown-renderer";
import { refLinkPrefixFor } from "../terminal/ref-link-store";
import { onPreviewThemeChanged } from "../theme/controller";
import { decorateAgentCodeBlocks, installAgentCodeCopy } from "./agent-code-copy";
import { hydrateAgentImages } from "./agent-images";
import { installAgentMermaid } from "./agent-mermaid";
import { installRegionSelect } from "./agent-region-select";
import { installReplySelection } from "./agent-reply-selection";
import { agentBlock, findingOpen } from "./block-store";
import { uploadAgentImage } from "./composer-store";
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
    safeLinksOnly: true,
  }),
  github: createMarkdownRenderer({
    html: "github",
    images: "direct",
    allowMermaid: true,
    safeLinksOnly: true,
  }),
};

interface CachedMarkdown {
  content: string;
  includeRefs: boolean;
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
  let host: HTMLDivElement | undefined;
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
    const findings =
      props.session === null || props.flavor !== "agent"
        ? undefined
        : agentPaneModel(props.session)?.findings();
    if (host !== undefined && findings !== undefined && findings.size > 0) {
      linkFindings(host, findings);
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
  onCleanup(() => {
    generation += 1;
    unsubscribeTheme?.();
    disposeMedia?.();
  });

  onMount(() => {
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
      if (session !== null) onCleanup(installFindingLinks(host, session));
      if (props.attachable && session !== null) {
        onCleanup(installReplySelection(host, session));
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
  if (cached === undefined || cached.content !== content || cached.includeRefs !== includeRefs) {
    const template = renderMarkdown(content);
    linkifyText(template, includeRefs);
    decorateAgentCodeBlocks(template);
    cached = { content, includeRefs, template };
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

// A finding's id written in emphasis or as code refers to that finding: it becomes a control that shows it.
function linkFindings(root: HTMLElement, findings: ReadonlyMap<string, unknown>): void {
  for (const mention of root.querySelectorAll("em, code")) {
    const id = mention.textContent ?? "";
    if (!findings.has(id) || mention.closest("a, pre, button") !== null) continue;
    const link = document.createElement("button");
    link.type = "button";
    link.className = "agent-finding-ref";
    link.dataset.finding = id;
    link.textContent = id;
    mention.replaceChildren(link);
  }
}

// Hovering a finding's mention says what it found; clicking shows its card in the pane, opened.
function installFindingLinks(host: HTMLElement, session: ClientSession): () => void {
  const mentioned = (event: Event) => {
    const link = (event.target as Element).closest<HTMLElement>("[data-finding]");
    const entry =
      link === null ? undefined : agentPaneModel(session)?.findings().get(link.dataset.finding!);
    return link === null || entry === undefined ? null : { link, entry };
  };
  const describe = (event: Event): void => {
    const mention = untrack(() => mentioned(event));
    if (mention === null) return;
    mention.link.title =
      untrack(() => agentBlock(session, mention.entry.block!.key))?.block.title ?? "";
  };
  const show = (event: Event): void => {
    const mention = untrack(() => mentioned(event));
    if (mention === null) return;
    findingOpen(session, mention.entry.id)[1](true);
    agentPaneModel(session)?.reveal(mention.entry.id);
  };
  host.addEventListener("pointerover", describe);
  host.addEventListener("click", show);
  return () => {
    host.removeEventListener("pointerover", describe);
    host.removeEventListener("click", show);
  };
}
