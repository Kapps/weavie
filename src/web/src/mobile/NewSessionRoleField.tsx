import { Cpu } from "lucide-solid";
import { createResource, type JSX, onCleanup, Show } from "solid-js";
import { backendPhase, requestSessionRoles, type SessionRoles } from "../bridge";
import type { ControlMenuOption } from "../chrome/ControlMenu";
import { NewSessionPicker } from "./NewSessionPicker";

/** How a start's role reads: its model and name, as the session's status line will. */
export function sessionRoleLabel(roles: SessionRoles, picked: string | null): string {
  const role = roles.roles.find((candidate) => candidate.name === (picked ?? roles.default));
  return role === undefined ? "Default model" : `${role.model} (${role.name})`;
}

/** The provider's roles as rows: the default starred, one that can't be taken greyed with its reason. */
export const sessionRoleOptions = (roles: SessionRoles): ControlMenuOption[] =>
  roles.roles.map((role) => ({
    id: role.name,
    label: role.name,
    description: role.unavailable,
    group: null,
    detail: role.summary,
    starred: role.name === roles.default,
    unavailable: role.unavailable !== null,
  }));

/** The role a new session starts on: the default until one is picked; absent for a provider with no roles. */
export function NewSessionRoleField(props: {
  active: boolean;
  backendId: string;
  providerId: string;
  role: string | null;
  onPick: (role: string) => void;
}): JSX.Element {
  const [roles] = createResource(
    // Asked once the host is online, and again for each provider the composer switches to.
    () =>
      props.active && backendPhase(props.backendId) === "online"
        ? ([props.backendId, props.providerId] as const)
        : null,
    ([backendId, providerId]) => {
      // A provider change or closing the composer abandons the listing it asked for.
      const listing = new AbortController();
      onCleanup(() => listing.abort());
      return requestSessionRoles(backendId, providerId, listing.signal);
    },
  );
  // Listed only while the composer is active and the listing answered; until then the start is on the default role.
  // A resource whose source went inactive stays "ready" with no value, so the value itself is checked.
  const listed = (): SessionRoles | null => {
    const value = roles.state === "ready" ? roles() : undefined;
    return value !== undefined && value.roles.length > 0 ? value : null;
  };
  return (
    <>
      <Show when={roles.state === "errored" ? (roles.error as Error) : null}>
        {(error) => (
          <small class="session-composer-error" role="alert">
            Couldn't list roles, so the session starts on the default: {error().message}
          </small>
        )}
      </Show>
      <Show when={listed()}>
        {(available) => (
          <NewSessionPicker
            label="Model and role"
            icon={<Cpu />}
            value={sessionRoleLabel(available(), props.role)}
            selected={props.role ?? available().default ?? ""}
            options={sessionRoleOptions(available())}
            action={null}
            busy={null}
            disabled={false}
            problem={null}
            open={props.active}
            onFocus={() => {}}
            onBlur={() => {}}
            onPick={props.onPick}
          />
        )}
      </Show>
    </>
  );
}
