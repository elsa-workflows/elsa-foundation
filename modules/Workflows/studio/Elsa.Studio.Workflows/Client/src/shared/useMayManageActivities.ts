import { useMay } from "@elsa-workflows/studio-sdk";

export function useMayManageActivities() {
  return useMay()("activities/design:manage");
}
