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

const INLINE_CODE_HOST = ".agent-markdown, .agent-finding-point-text";

/** Shows a copy button beside the inline code under the pointer, over the text there so that no line moves. */
export function installInlineCodeCopy(): () => void {
  let shown: HTMLElement | undefined;
  const hide = (): void => {
    shown?.remove();
    shown = undefined;
  };
  // Heard for the whole page: an element removed from under the pointer never says the pointer left it.
  const over = (event: PointerEvent): void => {
    // Touch has no hover, and a drag is selecting text.
    if (event.pointerType === "touch" || event.buttons !== 0) return;
    const target = event.target as Element;
    const code = target.closest<HTMLElement>("code");
    if (shown?.contains(target) || (code !== null && shown?.previousSibling === code)) return;
    hide();
    const host = code?.closest(INLINE_CODE_HOST);
    if (code && host && code.closest("pre") === null) shown = showInlineCopy(code, host);
  };
  document.addEventListener("pointerover", over);
  document.documentElement.addEventListener("pointerleave", hide);
  return () => {
    hide();
    document.removeEventListener("pointerover", over);
    document.documentElement.removeEventListener("pointerleave", hide);
  };
}

// The button hangs off an empty span after the code, so it scrolls and goes with the text.
function showInlineCopy(code: HTMLElement, host: Element): HTMLElement {
  const anchor = document.createElement("span");
  anchor.className = "agent-inline-copy";
  const button = copyButton("agent-inline-copy-button");
  // Reached by pointer only, since only the pointer shows it.
  button.tabIndex = -1;
  button.title = "Copy code";
  // A press keeps the focus and the selection where they are.
  button.addEventListener("mousedown", (event) => event.preventDefault());
  button.addEventListener("click", (event) => {
    // The code can sit in a link or a row with a click of its own.
    event.preventDefault();
    event.stopPropagation();
    writeClipboardExact(code.textContent ?? "");
    showCopied(button, () => "Copy code");
  });
  anchor.append(button);
  code.after(anchor);
  // Beside the end of the code's last line, but never past the edge that would clip it.
  const edge = (code.closest("table") ?? host).getBoundingClientRect().right;
  const end = [...code.getClientRects()].at(-1)!;
  const from = anchor.getBoundingClientRect();
  button.style.left = `${Math.min(end.right, edge - button.offsetWidth) - from.left}px`;
  button.style.top = `${end.top - from.top}px`;
  button.style.height = `${end.height}px`;
  return anchor;
}

/** Copies the focused code block, or the newest one in the active agent transcript. */
export function copyActiveAgentCodeBlock(): boolean {
  const active = document.activeElement;
  const block =
    (active instanceof Element ? active.closest<HTMLElement>(".agent-code-block") : null) ??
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
  showCopied(button, copyTitle);
  return true;
}

function showCopied(button: HTMLButtonElement, title: () => string): void {
  window.clearTimeout(resets.get(button));
  button.innerHTML = COPIED_ICON;
  button.title = "Copied";
  button.classList.add("copied");
  resets.set(
    button,
    window.setTimeout(() => {
      resets.delete(button);
      button.innerHTML = COPY_ICON;
      button.title = title();
      button.classList.remove("copied");
    }, COPIED_MS),
  );
}
