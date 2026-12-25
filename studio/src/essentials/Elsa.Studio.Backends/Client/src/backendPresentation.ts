import type { StudioBackendProfile } from "@elsa-workflows/studio-sdk";
import type { StudioStatusTone } from "@elsa-workflows/studio-ui";
import type { BackendConnectionsSnapshot } from "./connections";

export const backendsPath = "/settings/backends";
export const backendPath = (id: string) => `${backendsPath}/${encodeURIComponent(id)}`;

export const managedBy = (profile: StudioBackendProfile) => profile.source === "configuration" ? "Studio configuration" : "You";

/** Studio works with one backend at a time, so every other one is simply not connected. */
export function backendStatus({ active }: BackendConnectionsSnapshot, profile: StudioBackendProfile): { label: string; tone: StudioStatusTone; connected: boolean } {
  if (active?.profile.id !== profile.id) return { label: "Not connected", tone: "neutral", connected: false };
  return active.disposed || active.discoveryError
    ? { label: "Unavailable", tone: "danger", connected: false }
    : { label: "Connected", tone: "success", connected: true };
}
