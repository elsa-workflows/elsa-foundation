import type { StudioActivityDiagnosticFocusResult, StudioActivityDiagnosticLocation } from "@elsa-workflows/studio-sdk";

export const activityGraphDiagnosticFocusEvent = "elsa:activity-graph:focus-diagnostic-location";

export interface ActivityGraphDiagnosticFocusEventDetail {
  location: StudioActivityDiagnosticLocation;
  complete(result: StudioActivityDiagnosticFocusResult): void;
}

export function unsupportedGraphFocus(): StudioActivityDiagnosticFocusResult {
  return { kind: "unsupported", announcement: "Studio can't open the place of this problem in the designer." };
}
