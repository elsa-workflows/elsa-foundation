import { useMay } from "@elsa-workflows/studio-sdk";

export function useMayCreateWorkflows() {
  return useMay()("workflows/design:manage");
}
