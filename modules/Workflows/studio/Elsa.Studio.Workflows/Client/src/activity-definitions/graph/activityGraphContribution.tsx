import { lazyComponent, type StudioActivityDefinitionImplementationEditorContribution } from "@elsa-workflows/studio-sdk";
import { activityGraphDiagnosticFocusEvent, unsupportedGraphFocus, type ActivityGraphDiagnosticFocusEventDetail } from "./activityGraphDiagnosticFocus";

export const ActivityGraphImplementationEditor = lazyComponent(() => import("./ActivityGraphImplementationEditor").then(module => ({ default: module.ActivityGraphImplementationEditor })));
export const ActivityGraphPublicInterfaceEditor = lazyComponent(() => import("./ActivityGraphImplementationEditor").then(module => ({ default: module.ActivityGraphPublicInterfaceEditor })));

export const activityGraphImplementationEditorContribution = createActivityGraphContribution("1");
export const activityGraphSchema2ImplementationEditorContribution = createActivityGraphContribution("2");

function createActivityGraphContribution(schemaVersion: "1" | "2"): StudioActivityDefinitionImplementationEditorContribution {
  return {
    id: `elsa.activity-graph.schema-${schemaVersion}`,
    providerKey: "elsa.activity-graph",
    providerSchemaVersion: schemaVersion,
    createInitialImplementation: () => ({
      payload: {
        rootActivity: {
          nodeId: "root",
          activityVersionId: "",
          inputs: [],
          outputs: [],
          structure: null
        },
        variables: [],
        outputMappings: [],
        ...(schemaVersion === "2" ? { outcomeMappings: [] } : {})
      },
      layout: []
    }),
    focusDiagnosticLocation: ({ location, editorElement }) => {
      const focusRoot = editorElement.querySelector<HTMLElement>("[data-provider-diagnostic-focus-root]");
      if (location.providerKey !== "elsa.activity-graph" || !location.jsonPointer?.startsWith("/") || !focusRoot) return unsupportedGraphFocus();
      return new Promise(resolve => {
        const accepted = !focusRoot.dispatchEvent(new CustomEvent<ActivityGraphDiagnosticFocusEventDetail>(
          activityGraphDiagnosticFocusEvent,
          { bubbles: false, cancelable: true, detail: { location, complete: resolve } }
        ));
        if (!accepted) resolve(unsupportedGraphFocus());
      });
    },
    publicInterfaceComponent: ActivityGraphPublicInterfaceEditor,
    component: ActivityGraphImplementationEditor
  };
}
