import React from "react";
import { StatusChip } from "@elsa-workflows/studio-ui";

const tones: Record<string, "success" | "warning" | "danger"> = {
  loaded: "success", available: "success", active: "success", enabled: "success", compatible: "success",
  pending: "warning", warning: "warning",
  failed: "danger", incompatible: "danger"
};

/** A status as the host reports it, in lower case. */
export function ModuleStatusChip({ status, problems }: { status: string; problems?: boolean }) {
  const text = status.charAt(0).toUpperCase() + status.slice(1);
  if (problems && tones[status] === "success") return <StatusChip tone="warning">{text}, with problems</StatusChip>;
  return <StatusChip tone={tones[status] ?? "neutral"}>{text}</StatusChip>;
}
