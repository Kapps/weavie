import { Cpu } from "lucide-solid";
import { createResource, type JSX, onCleanup, Show } from "solid-js";
import { type AgentStart, backendPhase, requestSessionRoles, type SessionRoles } from "../bridge";
import { NewSessionPicker } from "./NewSessionPicker";
import {
  sessionStartId,
  sessionStartLabel,
  sessionStartOf,
  sessionStartOptions,
} from "./new-session-start";

/** The model a new session starts on: the provider default, an explicit model or a saved role. */
export function NewSessionModelField(props: {
  active: boolean;
  backendId: string;
  providerId: string;
  start: AgentStart;
  onPick: (start: AgentStart) => void;
}): JSX.Element {
  const [listing] = createResource(
    // Asked once the host is online, and again for each provider the composer switches to.
    () =>
      props.active && backendPhase(props.backendId) === "online"
        ? ([props.backendId, props.providerId] as const)
        : null,
    ([backendId, providerId]) => {
      // A provider change or closing the composer abandons the listing it asked for.
      const request = new AbortController();
      onCleanup(() => request.abort());
      return requestSessionRoles(backendId, providerId, request.signal);
    },
  );
  // Listed only while the composer is active and the listing answered; until then the start is on the default.
  // A resource whose source went inactive stays "ready" with no value, so the value itself is checked.
  const listed = (): SessionRoles | null => {
    const value = listing.state === "ready" ? listing() : undefined;
    return value !== undefined &&
      (value.setup !== null ||
        value.roles.length > 0 ||
        value.models.length > 0 ||
        value.error !== null)
      ? value
      : null;
  };
  return (
    <>
      <Show when={listing.state === "errored" ? (listing.error as Error) : null}>
        {(error) => (
          <small class="session-composer-error" role="alert">
            Couldn't list models, so the session starts on the default: {error().message}
          </small>
        )}
      </Show>
      <Show when={listed()}>
        {(available) => (
          <NewSessionPicker
            label="Model"
            icon={<Cpu />}
            value={sessionStartLabel(available(), props.start)}
            selected={sessionStartId(available(), props.start)}
            options={sessionStartOptions(available())}
            action={null}
            busy={null}
            disabled={false}
            problem={available().error}
            open={props.active}
            onFocus={() => {}}
            onBlur={() => {}}
            onPick={(id) => props.onPick(sessionStartOf(id))}
          />
        )}
      </Show>
    </>
  );
}
