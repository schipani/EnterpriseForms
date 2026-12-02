import { useEffect, useRef } from "react";

/**
 * Cross-tab propagation (Phase C14 §3.1, OD-C14-14 A; CLAUDE.md §4E "synchronize across tabs/devices").
 *
 * Messages carry only non-sensitive identifiers: never a preference value, a token or any record data. Every received message
 * is validated against an exact shape before it is acted on; anything else is ignored. Without `BroadcastChannel` (old browsers,
 * some test environments) nothing is sent and nothing is received: other tabs then pick a change up when they regain focus.
 */

export type BroadcastHandle<T> = {
  post(message: T): void;
  close(): void;
};

/** Opens a named channel. Returns `null` when `BroadcastChannel` is unavailable or cannot be constructed. */
export function openBroadcast<T>(name: string, isMessage: (value: unknown) => value is T, onMessage: (message: T) => void): BroadcastHandle<T> | null {
  if (typeof BroadcastChannel === "undefined") {
    return null;
  }
  let channel: BroadcastChannel;
  try {
    channel = new BroadcastChannel(name);
  } catch {
    return null;
  }
  const listener = (event: MessageEvent) => {
    if (isMessage(event.data)) {
      onMessage(event.data);
    }
  };
  channel.addEventListener("message", listener);
  return {
    post(message) {
      try {
        channel.postMessage(message);
      } catch {
        // A closed channel or a non-cloneable value: propagation is best effort; focus refetch remains.
      }
    },
    close() {
      channel.removeEventListener("message", listener);
      channel.close();
    },
  };
}

/** Name prefix of the organization-scoped preference channel; the full name is `ef-preferences:<organizationId>`. */
export const PREFERENCES_CHANNEL_PREFIX = "ef-preferences:";

export type PreferenceChangeMessage = {
  readonly kind: "preferences-changed";
  readonly organizationId: string;
  /** Opaque revision fingerprint of the tab's resolved preferences (e.g. `"<preferenceRevision>.<organizationSettingRevision>"`). */
  readonly revision: string;
};

const IDENTIFIER = /^[A-Za-z0-9-]{1,64}$/;
const REVISION = /^[A-Za-z0-9.:-]{1,64}$/;

export function preferencesChannelName(organizationId: string): string {
  return `${PREFERENCES_CHANNEL_PREFIX}${organizationId}`;
}

/** Exact-shape validation of a preference change message for one organization. */
export function isPreferenceChangeMessage(value: unknown, organizationId: string): value is PreferenceChangeMessage {
  if (typeof value !== "object" || value === null) {
    return false;
  }
  const candidate = value as Record<string, unknown>;
  return (
    Object.keys(candidate).length === 3 &&
    candidate["kind"] === "preferences-changed" &&
    candidate["organizationId"] === organizationId &&
    typeof candidate["revision"] === "string" &&
    REVISION.test(candidate["revision"])
  );
}

export type PreferenceChannel = {
  /** Tells the organization's other tabs which revision this tab now has. */
  announce(revision: string): void;
  close(): void;
};

/**
 * Opens the preference channel of one organization. Messages of another organization never reach `onRemoteChange` (the channel
 * name is organization-scoped and the organization id inside the message is checked as well). Returns `null` for an invalid
 * organization id or when `BroadcastChannel` is unavailable.
 */
export function openPreferenceChannel(organizationId: string, onRemoteChange: (message: PreferenceChangeMessage) => void): PreferenceChannel | null {
  if (!IDENTIFIER.test(organizationId)) {
    return null;
  }
  const handle = openBroadcast(preferencesChannelName(organizationId), (value): value is PreferenceChangeMessage => isPreferenceChangeMessage(value, organizationId), onRemoteChange);
  if (!handle) {
    return null;
  }
  return {
    announce(revision) {
      if (REVISION.test(revision)) {
        handle.post({ kind: "preferences-changed", organizationId, revision });
      }
    },
    close: () => handle.close(),
  };
}

/**
 * React: keeps the open tabs of the active organization in step. Whenever this tab observes a new `revision` of its resolved
 * preferences (after a save here, or after a refetch) it announces it; when another tab of the same organization announces a
 * revision this tab does not have, `onRemoteChange` runs (the app shell invalidates and refetches its preferences query).
 * Tabs converge: a tab that refetched announces the revision it now has, which the others already hold and ignore.
 * `organizationId` null (signed out) closes the channel; a change of organization closes the old channel and opens the new one.
 */
export function usePreferenceSync(options: { organizationId: string | null; revision: string | null; onRemoteChange: () => void }): void {
  const { organizationId, revision } = options;
  const onRemoteChange = useRef(options.onRemoteChange);
  onRemoteChange.current = options.onRemoteChange;
  const known = useRef<string | null>(revision);
  known.current = revision;
  const channel = useRef<PreferenceChannel | null>(null);

  useEffect(() => {
    if (!organizationId) {
      return;
    }
    const opened = openPreferenceChannel(organizationId, (message) => {
      if (message.revision !== known.current) {
        onRemoteChange.current();
      }
    });
    channel.current = opened;
    return () => {
      opened?.close();
      if (channel.current === opened) {
        channel.current = null;
      }
    };
  }, [organizationId]);

  useEffect(() => {
    if (organizationId && revision) {
      channel.current?.announce(revision);
    }
  }, [organizationId, revision]);
}
