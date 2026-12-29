import { flushSync } from "react-dom";
import type { StudioActivityDiagnostic, StudioActivityDiagnosticFocusResult } from "@elsa-workflows/studio-sdk";
import type { ActivityDefinitionDraftView } from "./activityDefinitionTypes";
import type { ActivityDefinitionContractEditorHandle } from "./contract/ActivityDefinitionContractEditor";

/** The views of the editor that each show one part of the contract. */
export type ContractView = "inputs" | "outputs" | "outcomes";

/** Whether a diagnostic names a place in the draft that an editor can try to open. */
export function hasDiagnosticPlace(diagnostic: StudioActivityDiagnostic) {
  return Boolean(diagnostic.location?.jsonPointer || diagnostic.location?.referenceKey);
}

export function isContractDiagnostic(
  providerKey: string | null | undefined,
  jsonPointer: string | null | undefined,
  referenceKey: string | null | undefined,
  draft: ActivityDefinitionDraftView
) {
  if (providerKey) return false;
  if (jsonPointer?.startsWith("/contract")) return true;
  if (!referenceKey) return false;
  return [...draft.contract.inputs, ...draft.contract.outputs, ...draft.contract.outcomes]
    .some(member => member.referenceKey === referenceKey);
}

export function contractDiagnosticView(pointer: string | null | undefined, referenceKey: string | null | undefined, contract: ActivityDefinitionDraftView["contract"]): ContractView {
  const section = /^\/contract\/(inputs|outputs|outcomes)(?:\/|$)/.exec(pointer ?? "")?.[1];
  if (section === "inputs" || section === "outputs" || section === "outcomes") return section;
  if (referenceKey) {
    if (contract.inputs.some(member => member.referenceKey === referenceKey)) return "inputs";
    if (contract.outputs.some(member => member.referenceKey === referenceKey)) return "outputs";
    if (contract.outcomes.some(member => member.referenceKey === referenceKey)) return "outcomes";
  }
  return "inputs";
}

export function focusContractDiagnostic(
  editor: HTMLElement | null,
  jsonPointer: string | null | undefined,
  referenceKey: string | null | undefined,
  handle: ActivityDefinitionContractEditorHandle | null
): StudioActivityDiagnosticFocusResult {
  if (!editor) return unsupportedDiagnosticFocus();
  const members = [...editor.querySelectorAll<HTMLElement>("[data-contract-index][data-contract-reference-key]")];
  const pointedMember = contractMemberAtPointer(members, jsonPointer);
  const pointerKind = /^\/contract\/(inputs|outputs|outcomes)(?:\/|$)/.exec(jsonPointer ?? "")?.[1].replace(/s$/, "");
  const referenced = referenceKey
    ? members.find(element => element.dataset.contractReferenceKey === referenceKey && (!pointerKind || element.dataset.contractKind === pointerKind))
    : null;
  const member = pointedMember && (!referenceKey || pointedMember.dataset.contractReferenceKey === referenceKey)
    ? pointedMember
    : referenced ?? pointedMember;
  if (member?.dataset.contractKind && member.dataset.contractReferenceKey) {
    flushSync(() => handle?.revealMember(member.dataset.contractReferenceKey!));
  }
  const field = contractFieldAtPointer(jsonPointer)
    ?? (member && referenceKey && /^\/contract\/(?:inputs|outputs|outcomes)$/.test(jsonPointer ?? "") ? "referenceKey" : null);
  const memberContexts = member ? [...editor.querySelectorAll<HTMLElement>("[data-contract-kind][data-contract-index][data-contract-reference-key]")]
    .filter(element => element.dataset.contractKind === member.dataset.contractKind && element.dataset.contractIndex === member.dataset.contractIndex && element.dataset.contractReferenceKey === member.dataset.contractReferenceKey) : [];
  const exact = member && field
    ? memberContexts.flatMap(context => [context, ...context.querySelectorAll<HTMLElement>("[data-contract-field]")])
      .find(element => element.dataset.contractField === field)
    : null;
  const memberDetails = memberContexts.find(context => context.matches("section.ad-contract-member-details"));
  const target = exact ?? memberDetails ?? member ?? editor.querySelector<HTMLElement>(".ad-contract-editor");
  if (!target) return unsupportedDiagnosticFocus();
  const fold = target.closest(".studio-disclosure-fold") ?? target.querySelector(".studio-disclosure-fold");
  const trigger = fold?.querySelector<HTMLButtonElement>(":scope > button[aria-expanded='false']");
  if (trigger) flushSync(() => trigger.click());
  const disabledContext = target.matches(":disabled")
    ? target.closest<HTMLElement>(".studio-form-control, label") ?? member
    : null;
  const control = disabledContext ?? target;
  if (disabledContext) disabledContext.tabIndex = -1;
  control.focus();
  control.scrollIntoView?.({ block: "center" });
  return {
    kind: "focused",
    announcement: disabledContext ? "Opened the setting. It can't be changed now." : "Opened the setting."
  };
}

export function isBoundaryMappingPointer(pointer?: string | null) {
  return pointer?.startsWith("/outcomeMappings") || pointer?.startsWith("/outputMappings");
}

export function focusBoundaryMappingDiagnostic(
  root: HTMLElement | null,
  pointer?: string | null,
  payload?: unknown
): StudioActivityDiagnosticFocusResult {
  const mappingIndex = /^\/outputMappings\/(0|[1-9][0-9]{0,3})(?:\/|$)/.exec(pointer ?? "")?.[1];
  if (mappingIndex !== undefined && payload && typeof payload === "object" && "outputMappings" in payload && Array.isArray(payload.outputMappings)) {
    const mapping = payload.outputMappings[Number(mappingIndex)] as { outputReferenceKey?: unknown } | undefined;
    const target = [...root?.querySelectorAll<HTMLElement>("[data-output-reference-key]") ?? []]
      .find(item => item.dataset.outputReferenceKey === mapping?.outputReferenceKey);
    return focusSettingControl(target?.querySelector<HTMLElement>("[data-output-source]") ?? null, "output value source");
  }
  const exactTarget = root?.querySelector<HTMLElement>(
    pointer?.startsWith("/outputMappings")
      ? ".ad-graph-output-mappings"
      : ".ad-graph-outcome-mappings"
  );
  const target = exactTarget ?? (root?.querySelector(".wf-lazy-skeleton") ? root : null);
  if (!target) return unsupportedDiagnosticFocus();
  target.tabIndex = -1;
  target.focus();
  target.scrollIntoView?.({ block: "center" });
  return {
    kind: "focused",
    announcement: !exactTarget
      ? "Focused the boundary mappings editor while its controls load. Use Focus location again when loading finishes."
      : pointer?.startsWith("/outputMappings")
      ? "Focused the boundary output mappings."
      : "Focused the boundary outcome mappings."
  };
}

export async function waitForSettingTarget(read: () => HTMLElement | null, isCurrent: () => boolean) {
  for (let attempt = 0; attempt < 80 && isCurrent(); attempt++) {
    const target = read();
    if (target) return target;
    await new Promise<void>(resolve => window.setTimeout(resolve, 25));
  }
  return null;
}

export function focusSettingControl(target: HTMLElement | null, label: string): StudioActivityDiagnosticFocusResult {
  if (!target) return unsupportedDiagnosticFocus();
  const control = target.querySelector<HTMLElement>("input:not(:disabled),select:not(:disabled),textarea:not(:disabled),button:not(:disabled)");
  const focused = control ?? target;
  if (!control) focused.tabIndex = -1;
  focused.focus();
  focused.scrollIntoView?.({ block: "center" });
  return { kind: "focused", announcement: `Focused the ${label}${control ? " control" : " settings context"}.` };
}

export function waitForNextFrame() {
  return new Promise<void>(resolve => {
    if (typeof window.requestAnimationFrame === "function") {
      window.requestAnimationFrame(() => resolve());
      return;
    }
    window.setTimeout(resolve, 0);
  });
}

function contractMemberAtPointer(members: HTMLElement[], jsonPointer: string | null | undefined) {
  const match = /^\/contract\/(inputs|outputs|outcomes)\/(\d+)(?:\/|$)/.exec(jsonPointer ?? "");
  if (!match) return null;
  const kind = match[1]?.slice(0, -1);
  const index = Number(match[2]);
  return members.find(element => element.dataset.contractKind === kind && Number(element.dataset.contractIndex) === index) ?? null;
}

function contractFieldAtPointer(jsonPointer: string | null | undefined) {
  const match = /^\/contract\/(?:inputs|outputs|outcomes)\/\d+\/(.+)$/.exec(jsonPointer ?? "");
  if (!match?.[1]) return null;
  return match[1].split("/").join(".");
}

export function unsupportedDiagnosticFocus(): StudioActivityDiagnosticFocusResult {
  return {
    kind: "unsupported",
    announcement: "Studio can't open the place of this problem here."
  };
}
