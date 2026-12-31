import { useMay } from "@elsa-workflows/studio-sdk";

export function useMayManageActivities() {
  return useMay()("activities/design:manage");
}

/** Changing what an activity does also takes the permission to author it, as the server's `edit-draft` action does. */
export function useMayEditActivities() {
  const may = useMay();
  return may("activities/design:manage") && may("activities/design:author");
}
