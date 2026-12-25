import React from "react";
import { StatusChip } from "@elsa-workflows/studio-ui";

const tones: Record<string, "success" | "warning" | "danger"> = {
  loaded: "success", available: "success", active: "success", enabled: "success", compatible: "success",
  pending: "warning", warning: "warning",
  failed: "danger", incompatible: "danger"
};

/** A status as the host reports it, in lower case. */
export function ModuleStatusChip({ status }: { status: string }) {
  return <StatusChip tone={tones[status] ?? "neutral"}>{status.charAt(0).toUpperCase() + status.slice(1)}</StatusChip>;
}
