import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { getChildSlots, type ActivityCatalogLookup } from "../workflow-model/workflowAdapter";
import { isPlainRecord } from "../workflow-model/workflowProperties";
import type { ActivityNode, WorkflowDefinitionState } from "../workflow-model/workflowTypes";
import { readVariableReference, WORKFLOW_SCOPE_ID } from "./scopedVariables";
import { planVariableRename } from "./variableRenameApi";

/** An activity's input or output that needs the variable. The key is empty for a place that is neither. */
interface VariableUse {
  nodeId: string;
  key: string;
}

/** The inputs and outputs bound to the variable by its key. Scripts name a variable instead, so they are not here. */
export function findVariableReferences(root: ActivityNode | null | undefined, scopeId: string, referenceKey: string, catalog?: ActivityCatalogLookup): VariableUse[] {
  const uses: VariableUse[] = [];
  const visit = (node: ActivityNode) => {
    const children = getChildSlots(node, catalog).flatMap(slot => slot.activities);
    const refers = (value: unknown): boolean => {
      if (Array.isArray(value)) return value.some(refers);
      if (!isPlainRecord(value) || children.some(child => child === value)) return false;
      const reference = value.type === "Variable" || value.expressionType === "Variable" ? readVariableReference(value.value)
        : "declaringScopeId" in value ? readVariableReference(value) : null;
      return reference?.referenceKey === referenceKey && (reference.declaringScopeId || WORKFLOW_SCOPE_ID) === scopeId
        || Object.values(value).some(refers);
    };
    const add = (key: string) => { if (!uses.some(use => use.nodeId === node.nodeId && use.key === key)) uses.push({ nodeId: node.nodeId, key }); };
    const { inputs, outputs, structure, intrinsic, ...authored } = node;
    for (const [key, value] of Object.entries(authored)) if (refers(value)) add(key);
    // An input or output that was not edited since it was loaded stays in its list; an edited one hides its entry there.
    for (const argument of [...inputs ?? [], ...outputs ?? []])
      if (isPlainRecord(argument) && typeof argument.referenceKey === "string" && !(argument.referenceKey in authored) && refers(argument.value)) add(argument.referenceKey);
    if (refers(structure) || refers(intrinsic)) add("");
    children.forEach(visit);
  };
  if (root) visit(root);
  return uses;
}

/** Everything known to need the variable: the bound inputs and outputs, and the scripts the server finds reading it. */
export async function findVariableUses({ context, state, scopeId, referenceKey, name, catalog }: {
  context: StudioEndpointContext;
  state: WorkflowDefinitionState;
  scopeId: string;
  referenceKey: string;
  name: string;
  catalog?: ActivityCatalogLookup;
}): Promise<VariableUse[]> {
  const uses = findVariableReferences(state.rootActivity, scopeId, referenceKey, catalog);
  try {
    // What a rename has to change is what reads the variable now. A script with a computed name only might read it.
    const plan = await planVariableRename(context, state, scopeId, referenceKey, `${name}_`);
    for (const { nodeId, inputKey } of [...plan?.edits ?? [], ...plan?.flags.filter(flag => flag.reason !== "ComputedRead" && flag.reason !== "Captured") ?? []])
      if (!uses.some(use => use.nodeId === nodeId && use.key === inputKey)) uses.push({ nodeId, key: inputKey });
  } catch {
    // The bound inputs and outputs are known without the server.
  }
  return uses;
}
