import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it } from "vitest";
import type { StudioActivityPropertyEditorContribution, StudioExpressionDescriptor } from "@elsa-workflows/studio-sdk";
import { ActivityDefinitionContractEditor } from "../ActivityDefinitionContractEditor";
import type { ActivityAuthoringCapabilities, ActivityContract } from "../activityDefinitionTypes";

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
    flushSync(() => root.render(<ActivityDefinitionContractEditor contract={contract} capabilities={catalog}
      expressions={[]} providerRequiredOutcomes={[]} baselineUnavailable={false}
      readOnly={readOnly} capabilitiesUnavailable={false} onChange={() => undefined}
      onLocalValidityChange={() => undefined} />));
    const driver = controlByAriaLabel<HTMLSelectElement>(container, "Storage provider");
    expect(driver.value).toBe(stored);
    expect(driver.disabled).toBe(disabled);
    expect([...driver.options].map(option => option.value)).toEqual([...new Set([stored, ...active])]);
    expect(driver.title).toContain(active.length ? "Only one compatible storage driver" : "No compatible storage driver");
    if (!active.includes(stored)) expect(driver.selectedOptions[0].disabled).toBe(true);
  });

  it("keeps an unsafe JSON default visible with a precision error and disables Apply", () => {
    const container = document.createElement("div");
    document.body.append(container);
    const root = createRoot(container);
    mountedRoots.push({ root, container });
    const catalog = capabilities();
    catalog.types[0] = { ...catalog.types[0], alias: "System.Text.Json.JsonElement", displayName: "JSON", defaultEditor: "json" };
    const contract = contractWithDefault({ Id: 1 });
    contract.inputs[0].type.alias = "System.Text.Json.JsonElement";
    let committed = false;
    flushSync(() => root.render(<ActivityDefinitionContractEditor contract={contract} capabilities={catalog}
      expressions={[]} providerRequiredOutcomes={[]} sourceVersionId={null} baselineUnavailable={false}
      readOnly={false} capabilitiesUnavailable={false} onChange={() => { committed = true; }}
      onLocalValidityChange={() => undefined} />));
    openMemberDetails(container, "input", "value");
    const source = '{"Id":9007199254740993}';
    change(controlByLabel<HTMLTextAreaElement>(container, "Value (JSON)"), source);
    expect(controlByLabel<HTMLTextAreaElement>(container, "Value (JSON)").value).toBe(source);
    expect(container.querySelector("[role='alert']")?.textContent).toContain("losing precision");
    expect((buttonByText(container, "Apply default") as HTMLButtonElement).disabled).toBe(true);
    expect(committed).toBe(false);
  });

  it("separates member settings and preserves staged defaults across tabs and advanced edits", () => {
    const container = document.createElement("div");
    document.body.append(container);
    const root = createRoot(container);
    mountedRoots.push({ root, container });
    let committed: ActivityContract | undefined;
    const advancedCapabilities = capabilities();
    advancedCapabilities.storageDriverKeys.push("elsa.memory");
    advancedCapabilities.types[0].compatibleStorageDriverKeys.push("elsa.memory");

    function Harness() {
      const [contract, setContract] = React.useState(() => contractWithDefault("hello"));
      const onChange = (next: ActivityContract) => {
        committed = next;
        setContract(next);
      };
      return <ActivityDefinitionContractEditor
        contract={contract}
        capabilities={advancedCapabilities}
        expressions={[{ type: "JavaScript", displayName: "JavaScript", editingMode: "text" } satisfies StudioExpressionDescriptor]}
        providerRequiredOutcomes={[]}
        sourceVersionId={null}
        baselineUnavailable={false}
        readOnly={false}
        capabilitiesUnavailable={false}
        onChange={onChange}
        onLocalValidityChange={() => undefined}
      />;
    }

    flushSync(() => root.render(<Harness />));
    openMemberDetails(container, "input", "value");
    const input = container.querySelector<HTMLElement>("[data-contract-kind='input'][data-contract-selected='true']")!;
    expect(input.hidden).toBe(false);
    const basicFields = input.querySelector<HTMLElement>(".ad-contract-fields")!;
    const basicLabels = [...basicFields.querySelectorAll(":scope label > span, :scope .ad-readonly-fact > span")].map(label => label.textContent?.trim());
    expect(basicLabels).toEqual(expect.arrayContaining(["Description", "Default"]));
    expect(basicLabels).toContain("Name");
    expect(basicFields.querySelector("[data-contract-field='type.alias']")).toBeTruthy();
    expect(basicLabels).toContain("Required");
    expect(basicLabels).not.toContain("Capability type");
    expect([...basicFields.querySelector<HTMLSelectElement>("[data-contract-field='default']")!.options].map(option => ({ text: option.textContent, value: option.value }))).toEqual([
      { text: "No default (clear)", value: "none" },
      { text: "Set value", value: "literal" },
      { text: "Null", value: "null" },
      { text: "Expression", value: "expression" }
    ]);

    const advanced = input.querySelectorAll<HTMLElement>("[role='tabpanel']")[2];
    expect(advanced.hidden).toBe(true);
    expect(basicFields.querySelector("[data-contract-field='referenceKey']")).toBeNull();
    expect(advanced.querySelector("[data-contract-field='referenceKey']")).toBeTruthy();
    expect(container.querySelector("[data-contract-field='storageDriverKey']")).toBeTruthy();
    expect(advanced.querySelector("[data-contract-field='type.alias']")).toBeNull();
    expect(advanced.querySelector("[data-contract-field='type.collectionKind']")).toBeNull();
    expect(advanced.querySelector("[data-contract-field='isNullable']")).toBeTruthy();
    expect(input.textContent).not.toContain("CLR type names");
    expect(input.textContent).not.toContain("Type alias");
    expect(container.textContent).not.toContain("exact-revision draft queue");
    const schemaDetails = container.querySelector<HTMLElement>("[data-contract-schema] .studio-disclosure-fold")!;
    expect(schemaDetails.dataset.open).toBe("false");
    expect(schemaDetails.textContent).toContain("Schema version");
    expect(container.querySelector(".ad-badge[data-contract-schema]")).toBeNull();
    expect(basicFields.querySelector<HTMLSelectElement>("[data-contract-field='default']")?.options).toHaveLength(4);

    const originalSource = controlByLabel<HTMLInputElement>(input, "Value");
    changeInput(originalSource, "pending default");
    click(buttonByText(input, "Presentation"));
    expect(basicFields.closest<HTMLElement>("[role='tabpanel']")!.hidden).toBe(true);
    changeInput(controlByLabel<HTMLInputElement>(input, "Display name"), "Friendly value");
    changeInput(controlByLabel<HTMLInputElement>(input, "Category"), "Customer");
    expect(input.querySelector("datalist option")?.getAttribute("value")).toBe("Customer");
    click(buttonByText(input, "Advanced"));
    expect(advanced.hidden).toBe(false);
    changeSelect(controlByAriaLabel<HTMLSelectElement>(container, "Storage provider"), "elsa.memory");
    click(buttonByText(input, "General"));
    const keyInput = advanced.querySelector<HTMLInputElement>("[data-contract-field='referenceKey']")!;
    changeInput(keyInput, "custom_reference");
    click(buttonByText(advanced, "Apply key"));
    expect(controlByLabel<HTMLInputElement>(input, "Value")).toBe(originalSource);
    expect(originalSource.value).toBe("pending default");
    expect(committed?.inputs[0]).toMatchObject({
      referenceKey: "custom_reference",
      displayName: "Friendly value",
      storageDriverKey: "elsa.memory"
    });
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
      return <ActivityDefinitionContractEditor contract={contract} capabilities={capabilities()}
        propertyEditors={[editor]} expressions={[]} providerRequiredOutcomes={[]}
        baselineUnavailable={false} readOnly={false} capabilitiesUnavailable={false}
        onChange={next => { committed = next; setContract(next); }} onLocalValidityChange={() => undefined} />;
    }
    flushSync(() => root.render(<Harness />));
    const row = container.querySelector("tr[data-contract-row-kind='input']")!;
    expect(row.querySelector("input, select")).toBeNull();
    expect(row.textContent).toContain("Edit input");
    openMemberDetails(container, "input", "value");
    click(buttonByText(container, "Presentation"));
    const select = container.querySelector<HTMLSelectElement>("[data-contract-field='uiHint']")!;
    expect(select.value).toBe("retired-editor");
    expect([...select.options].map(option => option.value)).toEqual(["", "retired-editor", "multiline", "custom-editor"]);
    changeInput(container.querySelector<HTMLInputElement>("input[type='search']")!, "multiline");
    expect([...select.options].map(option => option.value)).toEqual(["", "retired-editor", "multiline"]);
    expect(committed).toBeUndefined();
    changeSelect(select, "multiline");
    expect(committed?.inputs[0].uiHint).toBe("multiline");
    changeSelect(select, "");
    expect(committed?.inputs[0].uiHint).toBeNull();
  });

  it("keeps a blank input name visible, prevents close/member switching, then commits a corrected name and restores focus", () => {
    const container = document.createElement("div");
    document.body.append(container);
    const root = createRoot(container);
    mountedRoots.push({ root, container });
    let committed: ActivityContract | undefined;
    let locallyValid = true;
    function Harness() {
      const [contract, setContract] = React.useState(() => {
        const initial = contractWithDefault("hello");
        initial.inputs.push({ ...initial.inputs[0], referenceKey: "other", name: "Other" });
        return initial;
      });
      return <ActivityDefinitionContractEditor contract={contract} capabilities={capabilities()}
        expressions={[]} providerRequiredOutcomes={[]} baselineUnavailable={false}
        readOnly={false} capabilitiesUnavailable={false}
        onChange={next => { committed = next; setContract(next); }} onLocalValidityChange={valid => { locallyValid = valid; }} />;
    }
    flushSync(() => root.render(<Harness />));
    openMemberDetails(container, "input", "value");
    const pane = container.querySelector<HTMLElement>("section[data-contract-kind='input'][data-contract-reference-key='value']")!;
    const name = controlByLabel<HTMLInputElement>(pane, "Name");
    changeInput(name, "   ");
    expect(locallyValid).toBe(false);
    expect(name.getAttribute("aria-invalid")).toBe("true");
    click(buttonByText(pane, "Done editing"));
    expect(pane.hidden).toBe(false);
    expect(pane.querySelector("[role='alert']")?.textContent).toContain("Name cannot be blank");
    expect(document.activeElement).toBe(name);
    expect(committed).toBeUndefined();
    click(buttonByText(container, "Edit input Other"));
    expect(pane.hidden).toBe(false);
    changeInput(name, "Corrected");
    flushSync(() => name.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })));
    expect(committed?.inputs[0].name).toBe("Corrected");
    expect(locallyValid).toBe(true);
    click(buttonByText(pane, "Done editing"));
    expect(pane.hidden).toBe(true);
    expect(document.activeElement).toBe(buttonByText(container, "Edit input Corrected"));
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
      return <ActivityDefinitionContractEditor contract={contract} capabilities={catalog} expressions={[]}
        providerRequiredOutcomes={[]} baselineUnavailable={false} readOnly={false} capabilitiesUnavailable={false}
        onChange={next => { committed = next; setContract(next); }} onLocalValidityChange={() => undefined} />;
    }
    flushSync(() => root.render(<Harness />));
    openMemberDetails(container, "input", "value");
    const mode = controlByLabel<HTMLSelectElement>(container, "Default");
    changeSelect(mode, "literal");
    expect(mode.value).toBe("literal");
    click(buttonByText(container, "Apply default"));
    expect(committed?.inputs[0].default).toEqual({ syntax: "Literal", value: initial });
    changeSelect(mode, "null");
    click(buttonByText(container, "Apply default"));
    expect(committed?.inputs[0].default).toEqual({ syntax: "Literal", value: null });
    changeSelect(mode, "none");
    click(buttonByText(container, "Apply default"));
    expect(committed?.inputs[0].default).toBeNull();
  });

  it("discards invalid literal text without saving or confusing a missing default with null", () => {
    const container = document.createElement("div");
    document.body.append(container);
    const root = createRoot(container);
    mountedRoots.push({ root, container });
    const catalog = capabilities();
    catalog.types[0].defaultEditor = "json";
    const contract = contractWithDefault({ saved: true });
    let committed = false;
    flushSync(() => root.render(<ActivityDefinitionContractEditor contract={contract} capabilities={catalog}
      expressions={[]} providerRequiredOutcomes={[]} baselineUnavailable={false}
      readOnly={false} capabilitiesUnavailable={false} onChange={() => { committed = true; }}
      onLocalValidityChange={() => undefined} />));
    openMemberDetails(container, "input", "value");
    change(controlByLabel<HTMLTextAreaElement>(container, "Value (JSON)"), "{");
    click(buttonByText(container, "Discard default changes"));
    expect(controlByLabel<HTMLTextAreaElement>(container, "Value (JSON)").value).toContain('"saved": true');
    expect((buttonByText(container, "Apply default") as HTMLButtonElement).disabled).toBe(true);
    expect(committed).toBe(false);
  });

  it("keeps the warning for a stored type missing from the current capability catalog", () => {
    const container = document.createElement("div");
    document.body.append(container);
    const root = createRoot(container);
    mountedRoots.push({ root, container });
    const unavailableCapabilities = capabilities();
    unavailableCapabilities.types = [];

    flushSync(() => root.render(<ActivityDefinitionContractEditor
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

    expect(container.querySelector("[data-contract-kind='input'] [role='alert']")?.textContent).toContain("Stored type alias String is not an authorable capability selection");
  });

  it("resynchronizes a clean default candidate but preserves an active staged edit across upstream replacement", async () => {
    const container = document.createElement("div");
    document.body.append(container);
    const root = createRoot(container);
    mountedRoots.push({ root, container });

    function Harness() {
      const [contract, setContract] = React.useState(() => contractWithDefault(1));
      const replaceDefault = (value: unknown) => setContract(current => ({
        ...current,
        inputs: [{ ...current.inputs[0], default: value === undefined ? null : { syntax: "Literal", value } }]
      }));
      return <>
        <button type="button" onClick={() => replaceDefault(2)}>Replace upstream default</button>
        <button type="button" onClick={() => replaceDefault(undefined)}>Reset upstream default</button>
        <ActivityDefinitionContractEditor
          contract={contract}
          capabilities={capabilities()}
          expressions={[]}
          providerRequiredOutcomes={[]}
          sourceVersionId={null}
          baselineUnavailable={false}
          readOnly={false}
          capabilitiesUnavailable={false}
          onChange={setContract}
          onLocalValidityChange={() => undefined}
        />
      </>;
    }

    flushSync(() => root.render(<Harness />));
    openMemberDetails(container, "input", "value");
    expect(controlByLabel<HTMLTextAreaElement>(container, "Value (JSON)").value).toBe("1");

    click(buttonByText(container, "Replace upstream default"));
    await waitFor(() => expect(controlByLabel<HTMLTextAreaElement>(container, "Value (JSON)").value).toBe("2"));

    change(controlByLabel<HTMLTextAreaElement>(container, "Value (JSON)"), "3");
    click(buttonByText(container, "Reset upstream default"));
    await waitFor(() => expect(controlByLabel<HTMLTextAreaElement>(container, "Value (JSON)").value).toBe("3"));
    expect(controlByLabel<HTMLSelectElement>(container, "Default").value).toBe("literal");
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
      supportsNull: true,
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
  const label = [...container.querySelectorAll("label")].find(candidate =>
    [...candidate.querySelectorAll(":scope > span")].some(span => span.textContent?.trim() === text)
  );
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
