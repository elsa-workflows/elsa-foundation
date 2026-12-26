import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it } from "vitest";
import type { StudioActivityPropertyEditorContribution, StudioExpressionDescriptor } from "@elsa-workflows/studio-sdk";
import { ActivityDefinitionContractEditor } from "../ActivityDefinitionContractEditor";
import type { ActivityAuthoringCapabilities, ActivityContract } from "../../activityDefinitionTypes";

const mountedRoots: Array<{ root: ReturnType<typeof createRoot>; container: HTMLElement }> = [];

afterEach(() => {
  for (const mounted of mountedRoots.splice(0)) {
    flushSync(() => mounted.root.unmount());
    mounted.container.remove();
  }
});

describe("ActivityDefinitionContractEditor", () => {
  it.each([
    { readOnly: false, stored: "elsa.json", active: ["elsa.json"], disabled: false },
    { readOnly: true, stored: "elsa.json", active: ["elsa.json"], disabled: true },
    { readOnly: false, stored: "retired.driver", active: ["elsa.json"], disabled: false },
    { readOnly: false, stored: "retired.driver", active: [], disabled: true }
  ])("keeps the saved driver visible and authorizes available choices: %j", ({ readOnly, stored, active, disabled }) => {
    const container = document.createElement("div");
    document.body.append(container);
    const root = createRoot(container);
    mountedRoots.push({ root, container });
    const catalog = capabilities();
    catalog.storageDriverKeys = active;
    const contract = contractWithDefault("hello");
    contract.inputs[0].storageDriverKey = stored;
    flushSync(() => root.render(<ActivityDefinitionContractEditor memberKind="input" contract={contract} capabilities={catalog}
      expressions={[]} providerRequiredOutcomes={[]} baselineUnavailable={false}
      readOnly={readOnly} capabilitiesUnavailable={false} onChange={() => undefined}
      onLocalValidityChange={() => undefined} />));
    const driver = controlByLabel<HTMLSelectElement>(container, "Storage");
    expect(driver.value).toBe(stored);
    expect(driver.disabled).toBe(disabled);
    expect([...driver.options].map(option => option.value)).toEqual([...new Set([stored, ...active])]);
    if (!active.includes(stored)) expect(driver.selectedOptions[0].disabled).toBe(true);
  });

  it("keeps an unsafe JSON default visible with a precision error and does not save it", () => {
    const container = document.createElement("div");
    document.body.append(container);
    const root = createRoot(container);
    mountedRoots.push({ root, container });
    const catalog = capabilities();
    catalog.types[0] = { ...catalog.types[0], alias: "System.Text.Json.JsonElement", displayName: "JSON", defaultEditor: "json" };
    const contract = contractWithDefault({ Id: 1 });
    contract.inputs[0].type.alias = "System.Text.Json.JsonElement";
    let committed = false;
    flushSync(() => root.render(<ActivityDefinitionContractEditor memberKind="input" contract={contract} capabilities={catalog}
      expressions={[]} providerRequiredOutcomes={[]} sourceVersionId={null} baselineUnavailable={false}
      readOnly={false} capabilitiesUnavailable={false} onChange={() => { committed = true; }}
      onLocalValidityChange={() => undefined} />));
    openMemberDetails(container, "input", "value");
    const source = '{"Id":9007199254740993}';
    change(controlByLabel<HTMLTextAreaElement>(container, "Default value (JSON)"), source);
    expect(controlByLabel<HTMLTextAreaElement>(container, "Default value (JSON)").value).toBe(source);
    expect(container.querySelector("[role='alert']")?.textContent).toContain("losing precision");
    expect(committed).toBe(false);
  });

  it("offers only registered applicable editor hints and preserves an unknown stored hint until deliberately replaced", () => {
    const container = document.createElement("div");
    document.body.append(container);
    const root = createRoot(container);
    mountedRoots.push({ root, container });
    const editor: StudioActivityPropertyEditorContribution = {
      id: "test.hints", supports: () => true, component: () => null,
      authoringUiHints: [
        { value: "multiline", label: "Multiline text", defaultEditors: ["text"] },
        { value: "checkbox", label: "Checkbox", defaultEditors: ["boolean"] },
        { value: "custom-editor", label: "Extension editor" }
      ]
    };
    let committed: ActivityContract | undefined;
    function Harness() {
      const [contract, setContract] = React.useState(() => {
        const initial = contractWithDefault("hello");
        initial.inputs[0].uiHint = "retired-editor";
        return initial;
      });
      return <ActivityDefinitionContractEditor memberKind="input" contract={contract} capabilities={capabilities()}
        propertyEditors={[editor]} expressions={[]} providerRequiredOutcomes={[]}
        baselineUnavailable={false} readOnly={false} capabilitiesUnavailable={false}
        onChange={next => { committed = next; setContract(next); }} onLocalValidityChange={() => undefined} />;
    }
    flushSync(() => root.render(<Harness />));
    openMemberDetails(container, "input", "value");
    const select = container.querySelector<HTMLSelectElement>("[data-contract-field='uiHint']")!;
    expect(select.value).toBe("retired-editor");
    expect([...select.options].map(option => option.value)).toEqual(["", "retired-editor", "multiline", "custom-editor"]);
    changeSelect(select, "multiline");
    expect(committed?.inputs[0].uiHint).toBe("multiline");
    changeSelect(select, "");
    expect(committed?.inputs[0].uiHint).toBeNull();
  });

  it("restores the name when it is left empty, and keeps a display name that repeats it in step", async () => {
    const container = document.createElement("div");
    document.body.append(container);
    const root = createRoot(container);
    mountedRoots.push({ root, container });
    let committed: ActivityContract | undefined;
    function Harness() {
      const [contract, setContract] = React.useState(() => {
        const initial = contractWithDefault("hello");
        initial.inputs[0].displayName = "Value";
        return initial;
      });
      return <ActivityDefinitionContractEditor memberKind="input" contract={contract} capabilities={capabilities()}
        expressions={[]} providerRequiredOutcomes={[]} baselineUnavailable={false} readOnly={false} capabilitiesUnavailable={false}
        onChange={next => { committed = next; setContract(next); }} onLocalValidityChange={() => undefined} />;
    }
    flushSync(() => root.render(<Harness />));
    const name = container.querySelector<HTMLInputElement>("[data-contract-field='name']")!;
    const pressEnter = () => flushSync(() => name.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })));
    changeInput(name, "   ");
    expect(name.getAttribute("aria-invalid")).toBe("true");
    pressEnter();
    await waitFor(() => expect(name.value).toBe("Value"));
    expect(committed).toBeUndefined();
    changeInput(name, "Amount");
    pressEnter();
    await waitFor(() => expect(committed?.inputs[0]).toMatchObject({ name: "Amount", displayName: "Amount", referenceKey: "value" }));
  });

  it.each([
    { kind: "Single", editor: "json", initial: "" },
    { kind: "List", editor: "json", initial: [] },
    { kind: "Dictionary", editor: "json", initial: {} },
    { kind: "Single", editor: "boolean", initial: false },
    { kind: "Single", editor: "number", initial: 0 }
  ])("keeps literal mode separate from explicit null and absent: $kind/$editor", ({ kind, editor, initial }) => {
    const container = document.createElement("div");
    document.body.append(container);
    const root = createRoot(container);
    mountedRoots.push({ root, container });
    const catalog = capabilities();
    catalog.types[0] = { ...catalog.types[0], defaultEditor: editor, supportedCollectionKinds: [kind] };
    let committed: ActivityContract | undefined;
    function Harness() {
      const [contract, setContract] = React.useState(() => {
        const initial = contractWithDefault(null);
        initial.inputs[0].type.collectionKind = kind;
        initial.inputs[0].default = null;
        return initial;
      });
      return <ActivityDefinitionContractEditor memberKind="input" contract={contract} capabilities={catalog} expressions={[]}
        providerRequiredOutcomes={[]} baselineUnavailable={false} readOnly={false} capabilitiesUnavailable={false}
        onChange={next => { committed = next; setContract(next); }} onLocalValidityChange={() => undefined} />;
    }
    flushSync(() => root.render(<Harness />));
    openMemberDetails(container, "input", "value");
    const mode = controlByLabel<HTMLSelectElement>(container, "Default");
    changeSelect(mode, "literal");
    expect(mode.value).toBe("literal");
    expect(committed?.inputs[0].default).toEqual({ syntax: "Literal", value: initial });
    changeSelect(mode, "null");
    expect(committed?.inputs[0].default).toEqual({ syntax: "Literal", value: null });
    changeSelect(mode, "none");
    expect(committed?.inputs[0].default).toBeNull();
  });

  it("keeps the warning for a stored type missing from the current capability catalog", () => {
    const container = document.createElement("div");
    document.body.append(container);
    const root = createRoot(container);
    mountedRoots.push({ root, container });
    const unavailableCapabilities = capabilities();
    unavailableCapabilities.types = [];

    flushSync(() => root.render(<ActivityDefinitionContractEditor memberKind="input"
      contract={contractWithDefault("hello")}
      capabilities={unavailableCapabilities}
      expressions={[]}
      providerRequiredOutcomes={[]}
      sourceVersionId={null}
      baselineUnavailable={false}
      readOnly={false}
      capabilitiesUnavailable={false}
      onChange={() => undefined}
      onLocalValidityChange={() => undefined}
    />));

    expect(container.querySelector("[data-contract-kind='input'] [role='alert']")?.textContent).toContain("The type String can't be used here");
  });

  it("follows a default that changes elsewhere, keeps text that is not valid yet, and forgets the error with the field", async () => {
    const container = document.createElement("div");
    document.body.append(container);
    const root = createRoot(container);
    mountedRoots.push({ root, container });

    let valid = true;
    function Harness() {
      const [contract, setContract] = React.useState(() => contractWithDefault(1));
      const replaceDefault = (value: unknown) => setContract(current => ({
        ...current,
        inputs: [{ ...current.inputs[0], default: value === undefined ? null : { syntax: "Literal", value } }]
      }));
      return <>
        <button type="button" onClick={() => replaceDefault(2)}>Replace upstream default</button>
        <button type="button" onClick={() => replaceDefault(undefined)}>Reset upstream default</button>
        <ActivityDefinitionContractEditor memberKind="input"
          contract={contract}
          capabilities={capabilities()}
          expressions={[]}
          providerRequiredOutcomes={[]}
          sourceVersionId={null}
          baselineUnavailable={false}
          readOnly={false}
          capabilitiesUnavailable={false}
          onChange={setContract}
          onLocalValidityChange={next => { valid = next; }}
        />
      </>;
    }

    flushSync(() => root.render(<Harness />));
    openMemberDetails(container, "input", "value");
    expect(controlByLabel<HTMLTextAreaElement>(container, "Default value (JSON)").value).toBe("1");

    click(buttonByText(container, "Replace upstream default"));
    await waitFor(() => expect(controlByLabel<HTMLTextAreaElement>(container, "Default value (JSON)").value).toBe("2"));

    change(controlByLabel<HTMLTextAreaElement>(container, "Default value (JSON)"), "{");
    click(buttonByText(container, "Replace upstream default"));
    await waitFor(() => expect(controlByLabel<HTMLTextAreaElement>(container, "Default value (JSON)").value).toBe("{"));
    expect(controlByLabel<HTMLSelectElement>(container, "Default").value).toBe("literal");
    expect(valid).toBe(false);

    click(buttonByText(container, "Reset upstream default"));
    await waitFor(() => expect(valid).toBe(true));
    expect(container.textContent).not.toContain("Needs a correction");
  });
});

function contractWithDefault(value: unknown): ActivityContract {
  return {
    contractSchemaVersion: "1",
    inputs: [{
      referenceKey: "value",
      name: "Value",
      type: { alias: "String", collectionKind: "Single" },
      isRequired: false,
      isNullable: true,
      default: { syntax: "Literal", value },
      storageDriverKey: "elsa.json",
      durability: "Required"
    }],
    outputs: [],
    outcomes: []
  };
}

function capabilities(): ActivityAuthoringCapabilities {
  return {
    contractSchemaVersions: ["1"],
    activityTypeKeyRules: {
      serverGenerated: true,
      allowsPreCreationOverride: true,
      immutable: true,
      prefix: "elsa.user",
      pattern: "^elsa\\.user\\.",
      maximumLength: 160,
      collisionScope: "tenantId + activityTypeKey"
    },
    providers: [],
    types: [{
      alias: "String",
      displayName: "Text",
      category: "Primitive",
      defaultEditor: "text",
      supportedCollectionKinds: ["Single"],
      supportsDurability: true,
      compatibleStorageDriverKeys: ["elsa.json"]
    }],
    storageDriverKeys: ["elsa.json"],
    snapshotFingerprint: "sha256:test"
  };
}

function buttonByText(container: HTMLElement, text: string) {
  const button = [...container.querySelectorAll("button")].find(candidate => (candidate.textContent === text || candidate.getAttribute("aria-label") === text));
  if (!button) throw new Error(`Button '${text}' not found.`);
  return button;
}

function click(element: Element) {
  flushSync(() => element.dispatchEvent(new MouseEvent("click", { bubbles: true })));
}

function change(element: HTMLTextAreaElement, value: string) {
  flushSync(() => {
    Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, "value")?.set?.call(element, value);
    element.dispatchEvent(new Event("input", { bubbles: true }));
    element.dispatchEvent(new Event("change", { bubbles: true }));
  });
}

function controlByLabel<T extends HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement>(container: HTMLElement, text: string) {
  const label = [...container.querySelectorAll("label")].find(candidate => candidate.textContent?.trim() === text
    || [...candidate.querySelectorAll(":scope > span")].some(span => span.textContent?.trim() === text));
  const control = label?.control;
  if (!control) throw new Error(`Control labelled '${text}' not found.`);
  return control as T;
}

function controlByAriaLabel<T extends HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement>(container: HTMLElement, text: string) {
  const control = container.querySelector<T>(`[aria-label="${text}"]`);
  if (!control) throw new Error(`Control labelled '${text}' not found.`);
  return control;
}

function openMemberDetails(container: HTMLElement, kind: string, referenceKey: string) {
  const toggle = container.querySelector<HTMLButtonElement>(`button[data-member-kind="${kind}"][data-member-reference-key="${referenceKey}"]`);
  if (!toggle) throw new Error(`Contract member details '${kind}:${referenceKey}' not found.`);
  if (toggle.getAttribute("aria-expanded") !== "true") click(toggle);
}

function changeInput(element: HTMLInputElement, value: string) {
  flushSync(() => {
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")?.set?.call(element, value);
    element.dispatchEvent(new Event("input", { bubbles: true }));
    element.dispatchEvent(new Event("change", { bubbles: true }));
  });
}

function changeSelect(element: HTMLSelectElement, value: string) {
  flushSync(() => {
    Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, "value")?.set?.call(element, value);
    element.dispatchEvent(new Event("input", { bubbles: true }));
    element.dispatchEvent(new Event("change", { bubbles: true }));
  });
}

async function waitFor(assertion: () => void) {
  let lastError: unknown;
  for (let attempt = 0; attempt < 20; attempt += 1) {
    try {
      assertion();
      return;
    } catch (error) {
      lastError = error;
      await new Promise(resolve => setTimeout(resolve, 10));
    }
  }
  throw lastError;
}
