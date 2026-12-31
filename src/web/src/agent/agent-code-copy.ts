import { writeClipboardExact } from "../clipboard";
import { keyHint } from "../commands/key-hint";
import { CommandIds } from "../commands/types";

const COPY_ICON =
  '<svg viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="2" ' +
  'stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect width="14" height="14" x="8" y="8" ' +
  'rx="2" ry="2"/><path d="M4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2"/></svg>';
const COPIED_ICON =
  '<svg viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="2" ' +
  'stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M20 6 9 17l-5-5"/></svg>';
const COPIED_MS = 1500;
const resets = new WeakMap<HTMLButtonElement, number>();

/** Wraps each fenced code block in rendered agent markdown with a copy button. */
export function decorateAgentCodeBlocks(root: HTMLElement): void {
  for (const pre of root.querySelectorAll<HTMLElement>("pre:not(.mermaid-pending)")) {
    const holder = document.createElement("div");
    holder.className = "agent-code-block";
    pre.replaceWith(holder);
    holder.append(copyButton("agent-code-copy"), pre);
  }
}

function copyButton(className: string): HTMLButtonElement {
  const button = document.createElement("button");
  button.type = "button";
  button.className = className;
  button.setAttribute("aria-label", "Copy code");
  button.innerHTML = COPY_ICON;
  return button;
}

/** Delegates copy-button clicks and live shortcut titles for one rendered markdown host. */
export function installAgentCodeCopy(host: HTMLElement): () => void {
  const buttonOf = (event: Event): HTMLButtonElement | null =>
    event.target instanceof Element
      ? event.target.closest<HTMLButtonElement>(".agent-code-copy")
      : null;
  const click = (event: MouseEvent): void => {
    const block = buttonOf(event)?.closest<HTMLElement>(".agent-code-block");
    if (block != null) {
      copyBlock(block);
    }
  };
  const refreshTitle = (event: Event): void => {
    const button = buttonOf(event);
    if (button !== null && !resets.has(button)) {
      button.title = copyTitle();
    }
  };
  host.addEventListener("click", click);
  host.addEventListener("pointerover", refreshTitle);
  host.addEventListener("focusin", refreshTitle);
  return () => {
    host.removeEventListener("click", click);
    host.removeEventListener("pointerover", refreshTitle);
    host.removeEventListener("focusin", refreshTitle);
  };
}

// The page's one inline copy button, and the code it sits beside.
let inline: { code: HTMLElement; anchor: HTMLElement; button: HTMLButtonElement } | undefined;

function inlineCodeAt(target: Element): HTMLElement | null {
  const code = target.closest<HTMLElement>(":is(.agent-markdown, .agent-finding-point-text) code");
  return code?.closest("pre") ? null : code;
}

/** Shows a copy button beside the inline code under the pointer, over the text there so that no line moves. */
export function installInlineCodeCopy(): () => void {
  let y = 0;
  // Heard for the whole page: an element removed from under the pointer never says the pointer left it.
  const track = (event: PointerEvent): void => {
    // Touch has no hover, and a drag is selecting text.
    if (event.pointerType === "touch" || event.buttons !== 0) return;
    const target = event.target as Element;
    if (inline?.anchor.contains(target)) return;
    y = event.clientY;
    const code = inlineCodeAt(target);
    if (code === null) hideInlineCopy();
    else showInlineCopy(code, y);
  };
  const scrolled = (event: Event): void => {
    if (inline && event.target === inline.code.closest("table")) showInlineCopy(inline.code, y);
  };
  const stop = new AbortController();
  const { signal } = stop;
  document.addEventListener("pointerover", track, { signal });
  document.addEventListener("pointermove", track, { signal });
  document.addEventListener("scroll", scrolled, { capture: true, signal });
  document.documentElement.addEventListener("pointerleave", hideInlineCopy, { signal });
  return () => {
    stop.abort();
    hideInlineCopy();
  };
}

function hideInlineCopy(): void {
  inline?.anchor.remove();
  inline = undefined;
}

/** Puts the button at the end of the line of `code` at height `y`, never past the edge that would clip it. */
function showInlineCopy(code: HTMLElement, y: number): HTMLButtonElement {
  if (inline?.code !== code) {
    hideInlineCopy();
    inline = { code, ...inlineCopyAfter(code) };
  }
  const { anchor, button } = inline!;
  const box = code.closest("table, .agent-markdown, .agent-finding-point-text")!;
  const edge = box.getBoundingClientRect().right - button.offsetWidth;
  const lines = [...code.getClientRects()];
  const line = lines.find((rect) => y <= rect.bottom) ?? lines.at(-1)!;
  const from = anchor.getBoundingClientRect();
  button.style.left = `${Math.min(line.right, edge) - from.left}px`;
  button.style.top = `${line.top - from.top}px`;
  button.style.height = `${line.height}px`;
  return button;
}

// The button hangs off an empty span after the code, so it scrolls and goes with the text.
function inlineCopyAfter(code: HTMLElement): { anchor: HTMLElement; button: HTMLButtonElement } {
  const anchor = document.createElement("span");
  anchor.className = "agent-inline-copy";
  const button = copyButton("agent-inline-copy-button");
  // Copy Code is its keyboard path.
  button.tabIndex = -1;
  button.title = copyTitle();
  // A press keeps the focus and the selection where they are.
  button.addEventListener("mousedown", (event) => event.preventDefault());
  button.addEventListener("click", (event) => {
    // The code can sit in a link or a row with a click of its own.
    event.preventDefault();
    event.stopPropagation();
    copyInline(code, button);
  });
  anchor.append(button);
  code.after(anchor);
  return { anchor, button };
}

function copyInline(code: HTMLElement, button: HTMLButtonElement): void {
  writeClipboardExact(code.textContent ?? "");
  showCopied(button);
}

/**
 * Copies the inline code whose button shows or whose link has focus, else the focused code block, else the newest
 * one in the active agent transcript.
 */
export function copyActiveAgentCode(): boolean {
  const active = document.activeElement;
  if (inline?.code.isConnected) {
    copyInline(inline.code, inline.button);
    return true;
  }
  const code = active && inlineCodeAt(active);
  if (code) {
    copyInline(code, showInlineCopy(code, active.getBoundingClientRect().top));
    active.addEventListener("blur", hideInlineCopy, { once: true });
    return true;
  }
  const block =
    active?.closest<HTMLElement>(".agent-code-block") ??
    Array.from(
      document
        .querySelector(".agent-surface")
        ?.querySelectorAll<HTMLElement>(".agent-code-block") ?? [],
    ).at(-1);
  return block !== undefined && copyBlock(block);
}

function copyTitle(): string {
  return `Copy code${keyHint(CommandIds.copyAgentCodeBlock)}`;
}

function copyBlock(block: HTMLElement): boolean {
  const pre = block.querySelector("pre");
  const button = block.querySelector<HTMLButtonElement>(".agent-code-copy");
  if (pre === null || button === null) {
    return false;
  }
  writeClipboardExact((pre.textContent ?? "").replace(/\n$/, ""));
  showCopied(button);
  return true;
}

function showCopied(button: HTMLButtonElement): void {
  window.clearTimeout(resets.get(button));
  button.innerHTML = COPIED_ICON;
  button.title = "Copied";
  button.classList.add("copied");
  resets.set(
    button,
    window.setTimeout(() => {
      resets.delete(button);
      button.innerHTML = COPY_ICON;
      button.title = copyTitle();
      button.classList.remove("copied");
    }, COPIED_MS),
  );
}
