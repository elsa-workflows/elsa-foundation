import { useMay } from "@elsa-workflows/studio-sdk";

export const createWorkflowsPermission = "workflows/design:manage";

export function useMayCreateWorkflows() {
  return useMay()(createWorkflowsPermission);
}
