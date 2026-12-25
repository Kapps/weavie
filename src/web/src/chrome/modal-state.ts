import { setContext } from "../commands/context";

const openedListeners = new Set<() => void>();
interface ModalRequest {
  activate: () => void;
}

/** A modal's hold on the screen. */
export interface ModalClaim {
  /** Whether it is the modal the keyboard belongs to: shown, with no other opened over it. */
  onTop(): boolean;
  release(): void;
}

const pending: ModalRequest[] = [];
// The modals on screen, topmost last: one taken from the queue, then those its own controls opened over it.
const shown: ModalRequest[] = [];

const show = (request: ModalRequest): void => {
  shown.push(request);
  setContext("modalOpen", true);
  for (const listener of [...openedListeners]) {
    listener();
  }
  request.activate();
};

const claimOf = (request: ModalRequest): ModalClaim => ({
  onTop: () => shown[shown.length - 1] === request,
  release: () => {
    for (const list of [pending, shown]) {
      const index = list.indexOf(request);
      if (index >= 0) list.splice(index, 1);
    }
    if (shown.length > 0) {
      return;
    }
    const next = pending.shift();
    if (next === undefined) setContext("modalOpen", false);
    else show(next);
  },
});

/** Shows a modal once no other is on screen. */
export function requestModal(activate: () => void): ModalClaim {
  const request = { activate };
  if (shown.length === 0) show(request);
  else pending.push(request);
  return claimOf(request);
}

/** Shows a modal now, over the one whose control opened it. */
export function stackModal(activate: () => void): ModalClaim {
  const request = { activate };
  show(request);
  return claimOf(request);
}

/** Whether a modal is on screen. */
export function modalActive(): boolean {
  return shown.length > 0;
}

/** Subscribes transient overlays that must dismiss when a modal opens. */
export function onModalOpened(listener: () => void): () => void {
  openedListeners.add(listener);
  return () => openedListeners.delete(listener);
}
