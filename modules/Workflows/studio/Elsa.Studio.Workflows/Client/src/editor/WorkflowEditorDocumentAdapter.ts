import type { NativeBlockValidation } from "../blocks/NativeBlockCommands";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { WorkflowDefinitionDetails, WorkflowDraft } from "../workflow-model/workflowTypes";

/** An authoring document host; lifecycle operations remain exclusive to real workflow definitions. */
export interface WorkflowEditorDocumentAdapter {
  load(context: StudioEndpointContext, id: string): Promise<WorkflowDefinitionDetails>;
  save(context: StudioEndpointContext, draft: WorkflowDraft): Promise<WorkflowDraft>;
  validateCandidate?(context: StudioEndpointContext, draft: WorkflowDraft): Promise<NativeBlockValidation>;
  metadata(context: StudioEndpointContext, id: string, patch: { name: string; description?: string | null }): Promise<WorkflowDefinitionDetails>;
  /**
   * The assistant resource this document is (spec 1193 FR-024): a Reusable Workflow Template is its own resource, disclosed as
   * `workflows.template-editor` with its persisted revision, never as a workflow definition. Absent for a definition.
   */
  assistantResource?: { resourceType: "workflow-template"; contentType: "workflows.template-editor"; revision(): string | null };
}
