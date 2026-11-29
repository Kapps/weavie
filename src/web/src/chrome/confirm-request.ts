import { type Accessor, createSignal } from "solid-js";

/** A pending question a dialog renders, with the callback that answers it. */
export type ConfirmRequest<P, C> = P & { settle: (choice: C) => void };

/** One question at a time: asking again answers the open one with `dismissed`. */
export function createConfirmRequest<P extends object, C>(
  dismissed: C,
): [Accessor<ConfirmRequest<P, C> | null>, (payload: P) => Promise<C>] {
  const [request, setRequest] = createSignal<ConfirmRequest<P, C> | null>(null);
  const ask = (payload: P): Promise<C> => {
    request()?.settle(dismissed);
    return new Promise((resolve) =>
      setRequest(() => ({
        ...payload,
        settle: (choice: C) => {
          setRequest(null);
          resolve(choice);
        },
      })),
    );
  };
  return [request, ask];
}
