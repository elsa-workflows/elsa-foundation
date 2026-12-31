import type { WorkflowTag, WorkflowTagAssignment } from "../definitions/workflowOrganizationApi";

/** What a tag on a workflow is called, such as "Critical" or "Owning team: Billing". */
export function workflowTagLabel(assignment: WorkflowTagAssignment, catalog: readonly WorkflowTag[]) {
  const tag = catalog.find(item => item.id === assignment.tagId);
  const value = tag?.values.find(item => item.id === assignment.valueId);
  const label = tag ? `${tag.name}${assignment.valueId ? `: ${value?.name ?? "Unavailable value"}` : ""}` : `Unavailable tag: ${assignment.tagId}`;
  return `${label}${tag?.deprecated || value?.deprecated ? " (retired)" : ""}`;
}
