import { lazy, Suspense } from "react";
import type {
  StudioContributionRegistry,
  StudioExpressionEditorContribution,
  StudioExpressionEditorProps
} from "@elsa-workflows/studio-sdk";

const variableSyntax = "Variable";

// Registered when Studio starts; the editor itself loads with the first variable field.
const VariableReferenceEditor = lazy(() => import("./VariableReferenceEditor").then(module => ({ default: module.VariableReferenceEditor })));

export const variableReferenceContribution: StudioExpressionEditorContribution = {
  id: "studio.workflows.variable-reference",
  order: 100,
  presentsField: true,
  supports: context => context.syntax === variableSyntax,
  surfaces: {
    inline: (props: StudioExpressionEditorProps) => <Suspense fallback={<p className="wf-variable-picker-note" role="status">Loading variables…</p>}>
      <VariableReferenceEditor {...props} />
    </Suspense>
  },
  createDefaultValue: () => null
};

export function registerVariableReferenceContribution(
  registry: StudioContributionRegistry<StudioExpressionEditorContribution>
) {
  registry.add(variableReferenceContribution);
}
