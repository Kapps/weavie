import {
  createEffect,
  createMemo,
  type JSX,
  on,
  onCleanup,
  onMount,
  untrack,
  useContext,
} from "solid-js";
import type { ClientSession } from "../bridge";
import { findContentLinks } from "../content-links";
import { installContentNavigation } from "../content-navigation";
import { createMarkdownEngine, createMarkdownRenderer } from "../editor/preview/markdown-renderer";
import { hydrateMath } from "../editor/preview/math";
import { refLinkPrefixFor } from "../terminal/ref-link-store";
import { AgentImagePresentation } from "./AgentImage";
import { decorateAgentCodeBlocks, installAgentCodeCopy } from "./agent-code-copy";
import { hydrateAgentImages } from "./agent-images";
import { mountAgentMermaid } from "./agent-mermaid";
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

const agentProfile = {
  html: "none",
  images: "hosted",
  allowMermaid: true,
  math: false,
  safeLinksOnly: true,
} as const;

const renderers: Record<MarkdownFlavor, (content: string) => HTMLElement> = {
  agent: createMarkdownRenderer(agentProfile),
  github: createMarkdownRenderer({
    html: "github",
    images: "direct",
    allowMermaid: true,
    math: true,
    safeLinksOnly: true,
  }),
};

const inlineEngine = createMarkdownEngine({ ...agentProfile, images: "alt" });

export function renderAgentInlineMarkdown(content: string): DocumentFragment {
  return inlineEngine.sanitize(inlineEngine.markdown.renderInline(content));
}

function focusVisibleLinks(preview: HTMLElement): void {
  const links = preview.querySelectorAll<HTMLAnchorElement>("a[href]");
  if (!links.length) return;
  const observer = new IntersectionObserver(
    (entries) => {
      for (const entry of entries) {
        const link = entry.target as HTMLAnchorElement;
        link.tabIndex =
          entry.intersectionRect.height > 0 && entry.intersectionRect.width > 0 ? 0 : -1;
      }
    },
    { root: preview, threshold: Number.EPSILON },
  );
  for (const link of links) {
    link.tabIndex = -1;
    observer.observe(link);
  }
  onCleanup(() => observer.disconnect());
}

function installAgentNavigation(host: HTMLElement, session: () => ClientSession | null): void {
  onCleanup(installContentNavigation(host, session, () => null));
}

export function AgentInlineMarkdown(props: {
  content: string;
  session: ClientSession;
  /** CSS class applying the line clamp when this text is a preview. */
  clampClass?: string;
}): JSX.Element {
  const host = document.createElement("span");
  createEffect(() => {
    host.className = props.clampClass ?? "";
    host.replaceChildren(renderAgentInlineMarkdown(props.content));
    linkifyText(host, refLinkPrefixFor(props.session) !== null);
    if (props.clampClass) focusVisibleLinks(host);
  });
  installAgentNavigation(host, () => props.session);
  return host;
}

interface CachedMarkdown {
  content: string;
  flavor: MarkdownFlavor;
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
  const presentImage = useContext(AgentImagePresentation);
  const row = useContext(AgentRowContext);
  let host: HTMLDivElement | undefined;
  const mentions = useContext(FindingMentions);
  const findings = () =>
    mentions && props.session !== null && props.flavor === "agent"
      ? agentPaneModel(props.session)?.findings()
      : undefined;
  const markdown = createMemo((mounted: CachedMarkdown | undefined) => {
    const includeRefs = props.session !== null && refLinkPrefixFor(props.session) !== null;
    return renderCached(props.cacheKey, props.flavor, props.content, includeRefs, mounted);
  });
  const renderMermaid = createMemo(() => props.renderMermaid);
  createEffect(() => {
    const root = host!;
    const rendered = markdown().template.cloneNode(true);
    root.replaceChildren(...rendered.childNodes);
    const mentioned = untrack(findings);
    if (mentioned !== undefined) linkFindingMentions(root, mentioned);
    if (props.flavor === "github") hydrateMath(root);
    mountAgentMermaid(root, renderMermaid);
    createEffect(() => {
      if (props.session === null) return;
      onCleanup(
        props.flavor === "github"
          ? hydrateGithubMedia(root, props.session)
          : hydrateAgentImages(root, props.session, presentImage),
      );
    });
  });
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

  onMount(() => {
    if (host !== undefined) {
      installAgentNavigation(host, () => props.session);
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
  flavor: MarkdownFlavor,
  content: string,
  includeRefs: boolean,
  mounted: CachedMarkdown | undefined,
): CachedMarkdown {
  // Completion can give identical prose a new transcript entry. Both keys share its template.
  const matches = (entry: CachedMarkdown | undefined): entry is CachedMarkdown =>
    entry?.content === content && entry.flavor === flavor && entry.includeRefs === includeRefs;
  let cached = matches(mounted) ? mounted : renderedMarkdown.get(cacheKey);
  if (!matches(cached)) {
    const template = renderers[flavor](content);
    linkifyText(template, includeRefs);
    decorateAgentCodeBlocks(template);
    cached = { content, flavor, includeRefs, template };
  }
  renderedMarkdown.set(cacheKey, cached);
  return cached;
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
