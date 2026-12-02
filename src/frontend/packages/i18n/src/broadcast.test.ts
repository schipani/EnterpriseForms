import { renderHook } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { isPreferenceChangeMessage, openPreferenceChannel, preferencesChannelName, usePreferenceSync } from "./broadcast";

/** In-memory BroadcastChannel: delivers to every other open channel of the same name (never to the sender), like browsers do. */
class FakeBroadcastChannel {
  static open: FakeBroadcastChannel[] = [];
  readonly name: string;
  private readonly listeners = new Set<(event: MessageEvent) => void>();
  closed = false;
  constructor(name: string) {
    this.name = name;
    FakeBroadcastChannel.open.push(this);
  }
  addEventListener(_type: "message", listener: (event: MessageEvent) => void) {
    this.listeners.add(listener);
  }
  removeEventListener(_type: "message", listener: (event: MessageEvent) => void) {
    this.listeners.delete(listener);
  }
  postMessage(data: unknown) {
    if (this.closed) throw new Error("closed");
    for (const other of FakeBroadcastChannel.open) {
      if (other !== this && other.name === this.name && !other.closed) {
        for (const listener of other.listeners) listener({ data } as MessageEvent);
      }
    }
  }
  close() {
    this.closed = true;
    FakeBroadcastChannel.open = FakeBroadcastChannel.open.filter((c) => c !== this);
  }
}

const ORG_A = "0199a2b3-c4d5-7e6f-8123-456789abcdef";
const ORG_B = "0199a2b3-c4d5-7e6f-8123-456789abcdf0";

beforeEach(() => {
  FakeBroadcastChannel.open = [];
  vi.stubGlobal("BroadcastChannel", FakeBroadcastChannel);
});
afterEach(() => vi.unstubAllGlobals());

describe("preference channel", () => {
  it("is organization scoped by name and by content", () => {
    expect(preferencesChannelName(ORG_A)).toBe(`ef-preferences:${ORG_A}`);
    expect(isPreferenceChangeMessage({ kind: "preferences-changed", organizationId: ORG_A, revision: "4.2" }, ORG_A)).toBe(true);
    expect(isPreferenceChangeMessage({ kind: "preferences-changed", organizationId: ORG_B, revision: "4.2" }, ORG_A)).toBe(false);
    expect(isPreferenceChangeMessage({ kind: "preferences-changed", organizationId: ORG_A, revision: "4.2", languageCode: "fr" }, ORG_A)).toBe(false);
    expect(isPreferenceChangeMessage({ kind: "other", organizationId: ORG_A, revision: "4.2" }, ORG_A)).toBe(false);
    expect(isPreferenceChangeMessage({ kind: "preferences-changed", organizationId: ORG_A, revision: "<script>" }, ORG_A)).toBe(false);
    expect(isPreferenceChangeMessage("preferences-changed", ORG_A)).toBe(false);
    expect(isPreferenceChangeMessage(null, ORG_A)).toBe(false);
  });

  it("delivers a validated message to the other tabs of the same organization only", () => {
    const tabA2 = vi.fn();
    const tabB = vi.fn();
    const tabA1 = openPreferenceChannel(ORG_A, vi.fn())!;
    openPreferenceChannel(ORG_A, tabA2);
    openPreferenceChannel(ORG_B, tabB);
    tabA1.announce("5.1");
    expect(tabA2).toHaveBeenCalledWith({ kind: "preferences-changed", organizationId: ORG_A, revision: "5.1" });
    expect(tabB).not.toHaveBeenCalled();
    // A forged message on the organization's channel that carries another organization id is ignored.
    new FakeBroadcastChannel(preferencesChannelName(ORG_A)).postMessage({ kind: "preferences-changed", organizationId: ORG_B, revision: "9.9" });
    expect(tabA2).toHaveBeenCalledTimes(1);
  });

  it("refuses an invalid organization id and works without BroadcastChannel", () => {
    expect(openPreferenceChannel("../other", vi.fn())).toBeNull();
    vi.stubGlobal("BroadcastChannel", undefined);
    expect(openPreferenceChannel(ORG_A, vi.fn())).toBeNull();
  });
});

describe("usePreferenceSync", () => {
  it("announces a new revision and refetches in other tabs that do not have it; tabs converge without echo loops", () => {
    const refetchA = vi.fn();
    const refetchB = vi.fn();
    const tabA = renderHook((props: { revision: string | null }) => usePreferenceSync({ organizationId: ORG_A, revision: props.revision, onRemoteChange: refetchA }), { initialProps: { revision: "4.1" } });
    const tabB = renderHook((props: { revision: string | null }) => usePreferenceSync({ organizationId: ORG_A, revision: props.revision, onRemoteChange: refetchB }), { initialProps: { revision: "4.1" } });
    // Opening tab B announced 4.1, which tab A already has.
    expect(refetchA).not.toHaveBeenCalled();

    // The user saves in tab A: its preferences now carry revision 5.
    tabA.rerender({ revision: "5.1" });
    expect(refetchB).toHaveBeenCalledTimes(1);
    expect(refetchA).not.toHaveBeenCalled();

    // Tab B refetched and now holds 5.1: it announces it, which tab A already has, so nothing further happens.
    tabB.rerender({ revision: "5.1" });
    expect(refetchA).not.toHaveBeenCalled();
    expect(refetchB).toHaveBeenCalledTimes(1);

    // An organization-default change elsewhere changes the second component of the fingerprint.
    tabB.rerender({ revision: "5.2" });
    expect(refetchA).toHaveBeenCalledTimes(1);
    tabA.unmount();
    tabB.unmount();
    expect(FakeBroadcastChannel.open).toHaveLength(0);
  });

  it("closes the channel when signed out and ignores another organization's tabs", () => {
    const refetchA = vi.fn();
    const tabA = renderHook((props: { organizationId: string | null }) => usePreferenceSync({ organizationId: props.organizationId, revision: "1.1", onRemoteChange: refetchA }), { initialProps: { organizationId: ORG_A as string | null } });
    const tabB = renderHook(() => usePreferenceSync({ organizationId: ORG_B, revision: "7.7", onRemoteChange: vi.fn() }));
    expect(refetchA).not.toHaveBeenCalled();
    tabA.rerender({ organizationId: null });
    expect(FakeBroadcastChannel.open.map((c) => c.name)).toEqual([preferencesChannelName(ORG_B)]);
    tabB.unmount();
    tabA.unmount();
  });

  it("re-opens on the new organization's channel after an organization change", () => {
    const refetch = vi.fn();
    const tab = renderHook((props: { organizationId: string }) => usePreferenceSync({ organizationId: props.organizationId, revision: null, onRemoteChange: refetch }), { initialProps: { organizationId: ORG_A } });
    tab.rerender({ organizationId: ORG_B });
    expect(FakeBroadcastChannel.open.map((c) => c.name)).toEqual([preferencesChannelName(ORG_B)]);
    openPreferenceChannel(ORG_A, vi.fn())!.announce("3.3");
    expect(refetch).not.toHaveBeenCalled();
    openPreferenceChannel(ORG_B, vi.fn())!.announce("3.3");
    expect(refetch).toHaveBeenCalledTimes(1);
    tab.unmount();
  });
});
