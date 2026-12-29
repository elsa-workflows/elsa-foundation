import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { ScopedVariablesEditor, useDescriptorOptions, VariablesEditor, WorkflowDataView, WorkflowPropertiesView } from "../WorkflowPropertiesView";
import { WorkflowRunInputDialog } from "../../run-workflow/WorkflowRunInputDialog";
import type { WorkflowDefinitionDetails, WorkflowDraft, WorkflowInput } from "../../workflow-model/workflowTypes";
import { clearApiCapabilityCache } from "../../shared/capabilities";
import { createInput } from "../../workflow-model/workflowProperties";

let active: { root: Root; container: HTMLElement } | null = null;

afterEach(() => {
  clearApiCapabilityCache();
  if (active) {
    flushSync(() => active!.root.unmount());
    active.container.remove();
    active = null;
  }
});

function render(ui: React.ReactElement) {
  const container = document.createElement("div");
  document.body.appendChild(container);
  const root = createRoot(container);
  flushSync(() => root.render(ui));
  active = { root, container };
  return container;
}

function setSelectValue(select: HTMLSelectElement, value: string) {
  const setter = Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, "value")!.set!;
  setter.call(select, value);
  flushSync(() => select.dispatchEvent(new Event("change", { bubbles: true })));
}

function setInputValue(input: HTMLInputElement, value: string) {
  const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!;
  setter.call(input, value);
  flushSync(() => input.dispatchEvent(new Event("input", { bubbles: true })));
}

function click(element: HTMLElement) {
  flushSync(() => element.dispatchEvent(new MouseEvent("click", { bubbles: true })));
}

function incidentStrategyContext(
  name: string,
  loadCatalog: () => unknown | Promise<unknown>
) {
  const getJson = vi.fn(async (url: string) => {
    if (url === "/capabilities") {
      return { capabilities: [{
        id: "elsa.api.publishing",
        contractVersion: "1",
        links: [{ rel: "incident-strategies", href: "publishing/incident-strategies" }]
      }] };
    }
    return loadCatalog();
  });
  return {
    context: { baseUrl: `test://${name}`, http: { getJson } } as never,
    getJson
  };
}

const typeOptions = [
  { value: "String", label: "String", group: "Primitives" },
  { value: "Boolean", label: "Boolean", group: "Primitives" },
  { value: "DateTime", label: "Date/Time", group: "Primitives" },
  { value: "Elsa.Http.HttpRequest", label: "HTTP Request", group: "Http" }
];

const editorForAlias = (alias: string) => (alias === "Boolean" ? "checkbox" : alias === "DateTime" ? "date" : "text");

function variable(alias: string, collectionKind = "Single") {
  return { referenceKey: "v1", name: "V", type: { alias, collectionKind }, storageDriverType: null, default: null };
}

function DataView({ context, ...props }: Omit<React.ComponentProps<typeof WorkflowDataView>, "descriptors"> & { context: StudioEndpointContext }) {
  return <WorkflowDataView {...props} descriptors={useDescriptorOptions(context)} />;
}

describe("argument row editor", () => {
  it.each(["Single"])("authors %s JSON defaults as raw JSON syntax without narrowing numeric tokens", kind => {
    const onChange = vi.fn();
    const container = render(<VariablesEditor items={[variable("System.Text.Json.JsonElement", kind)]}
      typeOptions={[{ value: "System.Text.Json.JsonElement", label: "JSON" }]}
      storageOptions={[]} editorForAlias={() => "json"} onChange={onChange} />);
    const input = container.querySelector<HTMLTextAreaElement>("textarea[aria-label='Variable default value']")!;
    expect(input).not.toBeNull();
    const value = '{"Id":9007199254740993,"amount":1234567890.123456789012345}';
    const json = kind === "Single" ? value : `[${value}]`;
    const setter = Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, "value")!.set!;
    setter.call(input, json);
    flushSync(() => input.dispatchEvent(new Event("input", { bubbles: true })));
    expect(onChange.mock.calls.at(-1)![0][0].default).toEqual({ value: json, expressionType: "Object" });
  });

  it("offers activated storage compatible with each variable type, preserves an unavailable selection and leaves a new variable to the default", async () => {
    const getJson = vi.fn(async (url: string) => {
      if (url === "/capabilities") return { capabilities: [{
        id: "elsa.api.activity-design", contractVersion: "1",
        links: [{ rel: "activity-authoring-capabilities", href: "activity-options" }]
      }] };
      if (url === "/activity-options") return {
        storageDriverKeys: ["elsa.json", "elsa.number"],
        types: [
          { alias: "String", supportsDurability: true, compatibleStorageDriverKeys: ["elsa.json", "elsa.inactive"] },
          { alias: "Boolean", supportsDurability: true, compatibleStorageDriverKeys: ["elsa.number"] }
        ]
      };
      throw new Error(`Unexpected request ${url}`);
    });
    const onChange = vi.fn();
    const container = render(<ScopedVariablesEditor context={{ baseUrl: "test://storage-options", http: { getJson } } as never}
      variables={[
        { ...variable("String"), storageDriverType: "elsa.archived" },
        { ...variable("Boolean"), referenceKey: "v2", name: "Flag" }
      ]} onChange={onChange} />);
    await vi.waitFor(() => expect(container.querySelectorAll("select[aria-label='Variable storage driver']")).toHaveLength(2));
    const [textStorage, boolStorage] = [...container.querySelectorAll<HTMLSelectElement>("select[aria-label='Variable storage driver']")];
    await vi.waitFor(() => expect(textStorage.disabled).toBe(false));
    expect([...textStorage.options].map(option => option.value)).toEqual(["", "elsa.archived", "elsa.json"]);
    expect(textStorage.value).toBe("elsa.archived");
    expect(textStorage.selectedOptions[0].disabled).toBe(true);
    expect([...boolStorage.options].map(option => option.value)).toEqual(["", "elsa.number"]);
    expect(onChange).not.toHaveBeenCalled();
    setSelectValue(textStorage, "elsa.json");
    expect(onChange.mock.calls[0][0][0]).toMatchObject({ referenceKey: "v1", storageDriverType: "elsa.json" });
    click(container.querySelector<HTMLButtonElement>(".wf-properties-add")!);
    expect(onChange.mock.calls.at(-1)![0].at(-1)).toMatchObject({ type: { alias: "String" }, storageDriverType: null });
  });

  it("keeps storage read-only and preserves its value when the capability list is unavailable", async () => {
    const container = render(<ScopedVariablesEditor context={{ baseUrl: "test://storage-unavailable", http: { getJson: vi.fn(async () => { throw new Error("offline"); }) } } as never}
      variables={[{ ...variable("String"), storageDriverType: "elsa.archived" }]} onChange={vi.fn()} />);
    await vi.waitFor(() => expect(container.querySelector("select[aria-label='Variable storage driver']")).toBeTruthy());
    const select = container.querySelector<HTMLSelectElement>("select[aria-label='Variable storage driver']")!;
    await vi.waitFor(() => expect(select.options[0].textContent).toBe("Storage unavailable"));
    expect(select.disabled).toBe(true);
    expect(select.value).toBe("elsa.archived");
    expect(container.querySelector("input[aria-label='Variable storage driver']")).toBeNull();
  });
  it("renders the type dropdown grouped by category and a collection-kind dropdown", () => {
    const container = render(
      <VariablesEditor items={[variable("Boolean")]} typeOptions={typeOptions} storageOptions={null} editorForAlias={editorForAlias} onChange={vi.fn()} />
    );

    const typeSelect = container.querySelector<HTMLSelectElement>("select[aria-label='Variable type']")!;
    const groups = [...typeSelect.querySelectorAll("optgroup")].map(group => group.label);
    expect(groups).toEqual(["Primitives", "Http"]);
    expect(typeSelect.value).toBe("Boolean");

    const kindSelect = container.querySelector<HTMLSelectElement>("select[aria-label='Variable collection kind']")!;
    expect([...kindSelect.options].map(option => option.value)).toEqual(["Single", "Array", "List", "HashSet"]);
    expect(kindSelect.value).toBe("Single");
  });

  it("renders a type-aware default editor (checkbox for bool, date for datetime)", () => {
    const boolContainer = render(
      <VariablesEditor items={[variable("Boolean")]} typeOptions={typeOptions} storageOptions={null} editorForAlias={editorForAlias} onChange={vi.fn()} />
    );
    expect(boolContainer.querySelector("input[aria-label='Variable default value']")?.getAttribute("type")).toBe("checkbox");

    flushSync(() => active!.root.unmount());
    active!.container.remove();
    active = null;

    const dateContainer = render(
      <VariablesEditor items={[variable("DateTime")]} typeOptions={typeOptions} storageOptions={null} editorForAlias={editorForAlias} onChange={vi.fn()} />
    );
    expect(dateContainer.querySelector("input[aria-label='Variable default value']")?.getAttribute("type")).toBe("date");
  });

  it("updates only the collection kind, preserving the alias", () => {
    const onChange = vi.fn();
    const container = render(
      <VariablesEditor items={[variable("Boolean")]} typeOptions={typeOptions} storageOptions={null} editorForAlias={editorForAlias} onChange={onChange} />
    );

    setSelectValue(container.querySelector<HTMLSelectElement>("select[aria-label='Variable collection kind']")!, "Array");

    const next = onChange.mock.calls[0][0] as Array<Record<string, unknown>>;
    expect(next[0].type).toEqual({ alias: "Boolean", collectionKind: "Array" });
  });

  it("surfaces an unknown alias as a disabled option instead of dropping it", () => {
    const container = render(
      <VariablesEditor items={[variable("Some.Unresolved.Type")]} typeOptions={typeOptions} storageOptions={null} editorForAlias={editorForAlias} onChange={vi.fn()} />
    );

    const typeSelect = container.querySelector<HTMLSelectElement>("select[aria-label='Variable type']")!;
    const unresolved = [...typeSelect.options].find(option => option.value === "Some.Unresolved.Type");
    expect(unresolved).toBeDefined();
    expect(unresolved!.disabled).toBe(true);
    expect(typeSelect.value).toBe("Some.Unresolved.Type");
  });

  it("offers an empty item list for a non-Single collection kind", () => {
    const container = render(
      <VariablesEditor items={[variable("Boolean", "List")]} typeOptions={typeOptions} storageOptions={null} editorForAlias={editorForAlias} onChange={vi.fn()} />
    );
    expect(container.querySelector("input[aria-label='Variable default value']")).toBeNull();
    expect(container.querySelector(".wf-collection-add")?.textContent).toContain("Add item");
  });

  it("changing the collection kind of a blank-alias row does not invent a 'String' alias", () => {
    const onChange = vi.fn();
    const container = render(
      <VariablesEditor items={[variable("")]} typeOptions={typeOptions} storageOptions={null} editorForAlias={editorForAlias} onChange={onChange} />
    );

    setSelectValue(container.querySelector<HTMLSelectElement>("select[aria-label='Variable collection kind']")!, "List");

    const next = onChange.mock.calls[0][0] as Array<Record<string, unknown>>;
    expect(next[0].type).toEqual({ alias: "", collectionKind: "List" });
  });

  it("shows a non-conforming stored default in a text field, not a blanked date input", () => {
    const item = { referenceKey: "v1", name: "When", type: { alias: "DateTime", collectionKind: "Single" }, storageDriverType: null, default: { value: "2026-07-02T00:00:00", expressionType: "Literal" } };
    const container = render(
      <VariablesEditor items={[item]} typeOptions={typeOptions} storageOptions={null} editorForAlias={editorForAlias} onChange={vi.fn()} />
    );

    const input = container.querySelector<HTMLInputElement>("input[aria-label='Variable default value']")!;
    expect(input.getAttribute("type")).toBe("text");
    expect(input.value).toBe("2026-07-02T00:00:00");
  });
});

describe("properties view", () => {
  const rejectingContext = { baseUrl: "", http: { getJson: () => Promise.reject(new Error("404")) } } as never;

  const draft = (): WorkflowDraft => ({
    id: "draft-1",
    definitionId: "def-1",
    state: {
      variables: [],
      rootActivity: { nodeId: "root", activityVersionId: "v1", inputs: [], outputs: [] },
      inputs: [{ name: "In", type: { alias: "String", collectionKind: "Single" }, displayName: "In", storageDriverType: null }],
      outputs: [{ name: "Out", type: { alias: "String", collectionKind: "Single" }, displayName: "Out" }]
    },
    layout: [],
    validationErrors: []
  });

  const details = (): WorkflowDefinitionDetails => ({
    definition: { id: "def-1", name: "My WF", description: "A flow", createdAt: "", lastModifiedAt: "", versionCount: 1 },
    versions: []
  });

  it.each([
    ["variables", "Not saved. After the workflow waits, the value starts from its default again."],
    ["outputs", "Not saved. The value is lost when the workflow waits."]
  ] as const)("says what memory-only storage does to %s", (section, note) => {
    const state = draft();
    state.state[section] = [{ referenceKey: "scratch", name: "Scratch", type: { alias: "String", collectionKind: "Single" }, storageDriverType: "elsa.memory" }] as never[];
    const container = render(<DataView section={section} draft={state} context={rejectingContext} onStateChange={vi.fn()} />);
    const storage = container.querySelector(`[aria-label='${section === "outputs" ? "Output" : "Variable"} storage driver']`)!;
    expect(container.querySelector(`[id="${storage.getAttribute("aria-describedby")}"]`)?.textContent).toBe(note);
  });

  it.each(["inputs", "outputs"] as const)("shows collection kinds and storage in the %s tab", section => {
    const container = render(<DataView section={section} draft={draft()} context={rejectingContext} onStateChange={vi.fn()} />);
    const name = section === "inputs" ? "Input" : "Output";
    expect(container.querySelector(`select[aria-label='${name} collection kind']`)).not.toBeNull();
    expect(container.querySelector(`select[aria-label='${name} storage driver']`)).not.toBeNull();
  });

  it("authors and clears a literal workflow input default, including an explicit empty string", async () => {
    const workflow = draft();
    workflow.state.inputs = [{
      referenceKey: "input-1",
      name: "Greeting",
      type: { alias: "String", collectionKind: "Single" },
      displayName: "Greeting",
      description: "",
      category: "",
      uiHint: "singleline",
      storageDriverType: null,
      isRequired: true,
      isNullable: false
    } as WorkflowInput];
    const onStateChange = vi.fn();
    const context = {
      baseUrl: "test://workflow-input-default-types",
      http: {
        getJson: vi.fn(async (url: string) => {
          if (url === "/capabilities") return { capabilities: [{
            id: "elsa.api.expressions",
            contractVersion: "1",
            links: [{ rel: "variable-types", href: "expressions/variable-types" }]
          }] };
          if (url === "/expressions/variable-types") return { items: [{ alias: "String", defaultEditor: "text" }] };
          return { items: [] };
        })
      }
    } as never;
    const container = render(<DataView section="inputs" draft={workflow} context={context} onStateChange={onStateChange} />);

    const enabled = container.querySelector<HTMLInputElement>("input[aria-label='Default for Greeting']")!;
    expect(enabled.checked).toBe(false);
    await vi.waitFor(() => expect(enabled.disabled).toBe(false));
    click(enabled);

    const producer = onStateChange.mock.calls[0][0] as (state: WorkflowDraft["state"]) => WorkflowDraft["state"];
    const updatedState = producer(workflow.state);
    expect(updatedState.inputs![0]).toMatchObject({ defaultValue: "", defaultSyntax: "Literal" });

    flushSync(() => active!.root.render(<DataView section="inputs" draft={{ ...workflow, state: updatedState }} context={context} onStateChange={onStateChange} />));
    const clear = container.querySelector<HTMLInputElement>("input[aria-label='Default for Greeting']")!;
    expect(clear.checked).toBe(true);
    click(clear);

    const clearProducer = onStateChange.mock.calls.at(-1)![0] as (state: WorkflowDraft["state"]) => WorkflowDraft["state"];
    const clearedInput = clearProducer(updatedState).inputs![0] as Record<string, unknown>;
    expect("defaultValue" in clearedInput).toBe(false);
    expect("defaultSyntax" in clearedInput).toBe(false);
  });

  it("uses a type-aware numeric editor and stores its typed literal value", async () => {
    const workflow = draft();
    workflow.state.inputs = [{
      referenceKey: "input-1",
      name: "Max",
      type: { alias: "Int32", collectionKind: "Single" },
      displayName: "Max",
      description: "",
      category: "",
      uiHint: "singleline",
      storageDriverType: null,
      isRequired: true,
      isNullable: false
    } as WorkflowInput];
    const onStateChange = vi.fn();
    const getJson = vi.fn(async (url: string) => {
      if (url === "/capabilities") return { capabilities: [{
        id: "elsa.api.expressions",
        contractVersion: "1",
        links: [{ rel: "variable-types", href: "expressions/variable-types" }]
      }] };
      if (url === "/expressions/variable-types") return { items: [{ alias: "Int32", defaultEditor: "number" }] };
      return { items: [] };
    });
    const container = render(<DataView section="inputs" draft={workflow} context={{ baseUrl: "test://workflow-input-numeric-default", http: { getJson } } as never} onStateChange={onStateChange} />);
    await vi.waitFor(() => expect(getJson).toHaveBeenCalledTimes(2));
    await vi.waitFor(() => expect(container.querySelector("select[aria-label='Input type']")).not.toBeNull());
    click(container.querySelector<HTMLInputElement>("input[aria-label='Default for Max']")!);
    await vi.waitFor(() => expect(container.querySelector<HTMLInputElement>("input[aria-label='Input default value']")?.type).toBe("number"));
    const value = container.querySelector<HTMLInputElement>("input[aria-label='Input default value']")!;
    setInputValue(value, "10");

    const producer = onStateChange.mock.calls.at(-1)![0] as (state: WorkflowDraft["state"]) => WorkflowDraft["state"];
    expect(producer(workflow.state).inputs![0]).toMatchObject({ defaultValue: 10, defaultSyntax: "Literal" });
  });

  it("keeps invalid JSON defaults local and recovers when the author corrects them", async () => {
    const workflow = draft();
    workflow.state.inputs = [{
      referenceKey: "input-1",
      name: "Payload",
      type: { alias: "JsonElement", collectionKind: "Single" },
      displayName: "Payload",
      description: "",
      category: "",
      uiHint: "singleline",
      storageDriverType: null,
      isRequired: false,
      isNullable: true
    } as WorkflowInput];
    const onStateChange = vi.fn();
    const getJson = vi.fn(async (url: string) => {
      if (url === "/capabilities") return { capabilities: [{
        id: "elsa.api.expressions",
        contractVersion: "1",
        links: [{ rel: "variable-types", href: "expressions/variable-types" }]
      }] };
      if (url === "/expressions/variable-types") return { items: [{ alias: "JsonElement", defaultEditor: "json" }] };
      return { items: [] };
    });
    const context = { baseUrl: "test://workflow-input-json-default", http: { getJson } } as never;
    const container = render(<DataView section="inputs" draft={workflow} context={context} onStateChange={onStateChange} />);
    const hasDefault = container.querySelector<HTMLInputElement>("input[aria-label='Default for Payload']")!;
    expect(hasDefault.disabled).toBe(true);
    await vi.waitFor(() => expect(hasDefault.disabled).toBe(false));

    click(hasDefault);
    const value = container.querySelector<HTMLTextAreaElement>("textarea[aria-label='Input default value']")!;
    expect(value).not.toBeNull();
    const setter = Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, "value")!.set!;
    setter.call(value, "{invalid");
    flushSync(() => value.dispatchEvent(new Event("input", { bubbles: true })));
    expect(container.textContent).toContain("Invalid JSON.");
    expect(onStateChange).toHaveBeenCalledOnce();

    setter.call(value, "{\"id\":10}");
    flushSync(() => value.dispatchEvent(new Event("input", { bubbles: true })));
    const producer = onStateChange.mock.calls.at(-1)![0] as (state: WorkflowDraft["state"]) => WorkflowDraft["state"];
    expect(producer(workflow.state).inputs![0]).toMatchObject({ defaultValue: { id: 10 }, defaultSyntax: "Literal" });
  });

  it("reads an Object input's string default as JSON text and keeps the author's layout once saved (#3190)", async () => {
    const workflow = draft();
    workflow.state.inputs = [{
      referenceKey: "input-1",
      name: "Order",
      type: { alias: "Object", collectionKind: "Single" },
      displayName: "Order",
      description: "",
      category: "",
      uiHint: "singleline",
      storageDriverType: null,
      isRequired: false,
      isNullable: true,
      defaultValue: "text",
      defaultSyntax: "Literal"
    } as WorkflowInput];
    const getJson = vi.fn(async (url: string) => {
      if (url === "/capabilities") return { capabilities: [{
        id: "elsa.api.expressions",
        contractVersion: "1",
        links: [{ rel: "variable-types", href: "expressions/variable-types" }]
      }] };
      if (url === "/expressions/variable-types") return { items: [{ alias: "Object", defaultEditor: "json" }] };
      return { items: [] };
    });
    const context = { baseUrl: "test://workflow-input-object-default", http: { getJson } } as never;
    let latest = workflow;
    function Host() {
      const [current, setCurrent] = React.useState(workflow);
      latest = current;
      return <DataView section="inputs" draft={current} context={context}
        onStateChange={producer => setCurrent(value => ({ ...value, state: producer(value.state) }))} />;
    }
    const container = render(<Host />);
    const field = () => container.querySelector<HTMLTextAreaElement>("textarea[aria-label='Input default value']");
    await vi.waitFor(() => expect(field()).not.toBeNull());
    // A stored string is JSON text in the JSON editor, so it parses back to the same string.
    expect(field()!.value).toBe('"text"');
    expect(container.textContent).not.toContain("Invalid JSON.");

    const formatted = '{\n  "id": 10,\n  "lines": [1, 2]\n}';
    const setter = Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, "value")!.set!;
    setter.call(field()!, formatted);
    flushSync(() => field()!.dispatchEvent(new Event("input", { bubbles: true })));
    await vi.waitFor(() => expect(latest.state.inputs![0]).toMatchObject({ defaultValue: { id: 10, lines: [1, 2] }, defaultSyntax: "Literal" }));
    // Let the saved input re-render the cell and run its effects before reading the field.
    await new Promise(resolve => setTimeout(resolve, 20));
    flushSync(() => undefined);
    expect(field()!.value).toBe(formatted);
  });

  it("marks a workflow input as sensitive", () => {
    const workflow = draft();
    workflow.state.inputs = [createInput({ name: "Pin" })];
    const onStateChange = vi.fn();
    const container = render(
      <DataView section="inputs" draft={workflow} context={rejectingContext} onStateChange={onStateChange} />
    );

    flushSync(() => container.querySelector<HTMLInputElement>("input[aria-label='Input sensitive']")!.click());

    const produceState = onStateChange.mock.calls[0][0] as (state: WorkflowDraft["state"]) => WorkflowDraft["state"];
    expect(produceState(workflow.state).inputs).toEqual([{ ...(workflow.state.inputs[0] as WorkflowInput), isSensitive: true }]);
  });

  it("uses the renamed default input display name in the run dialog", () => {
    const workflow = draft();
    workflow.state.inputs = [{
      referenceKey: "input-1",
      name: "Input1",
      type: { alias: "String", collectionKind: "Single" },
      displayName: "Input1",
      description: "",
      category: "",
      uiHint: "singleline",
      storageDriverType: null,
      isRequired: false,
      isNullable: false
    } as WorkflowInput];
    const onStateChange = vi.fn();
    const container = render(
      <DataView section="inputs" draft={workflow} context={rejectingContext} onStateChange={onStateChange} />
    );

    setInputValue(container.querySelector<HTMLInputElement>("input[aria-label='Input name']")!, "Max");

    const produceState = onStateChange.mock.calls[0][0] as (state: WorkflowDraft["state"]) => WorkflowDraft["state"];
    const updatedState = produceState(workflow.state);
    flushSync(() => active!.root.render(
      <WorkflowRunInputDialog inputs={updatedState.inputs as WorkflowInput[]} onSubmit={vi.fn()} onCancel={vi.fn()} />
    ));

    expect(document.querySelector("[role=dialog] input[aria-label='Max']")).not.toBeNull();
  });

  it("keeps workflow declarations and version history out of general Properties", () => {
    const container = render(<WorkflowPropertiesView details={details()} draft={draft()} context={rejectingContext} onStateChange={vi.fn()} onDefinitionMetaChange={vi.fn()} />);
    const headings = [...container.querySelectorAll("h3")].map(item => item.textContent);
    expect(headings).toEqual(["Runs"]);
  });

  it("requests variable types only through the Expressions capability", async () => {
    const getJson = vi.fn(async (url: string) => url === "/capabilities"
      ? { capabilities: [{
          id: "elsa.api.expressions",
          contractVersion: "1",
          links: [{ rel: "variable-types", href: "expressions/variable-types" }]
        }] }
      : { items: [] });
    const context = { baseUrl: "test://properties", http: { getJson } } as never;

    render(
      <DataView section="variables" draft={draft()} context={context} onStateChange={vi.fn()} />
    );

    await vi.waitFor(() => expect(getJson).toHaveBeenCalledTimes(2));
    expect(getJson).toHaveBeenNthCalledWith(1, "/capabilities");
    expect(getJson).toHaveBeenNthCalledWith(2, "/expressions/variable-types");
  });

  it("writes the chosen persistence mode while preserving sibling strategy options", () => {
    const workflow = draft();
    workflow.state.strategyOptions = {
      futureOption: { preserve: true },
      incidentStrategy: { alias: "Fault", version: "1" }
    };
    const onStateChange = vi.fn();
    const container = render(
      <WorkflowPropertiesView details={details()} draft={workflow} context={rejectingContext} onStateChange={onStateChange} onDefinitionMetaChange={vi.fn()} />
    );

    const select = container.querySelector<HTMLSelectElement>("#wf-persistence-mode")!;
    expect(select.value).toBe("");
    expect([...select.options].map(option => option.value)).toEqual(["", "Durable", "Balanced", "Ephemeral"]);
    setSelectValue(select, "Ephemeral");

    const producer = onStateChange.mock.calls[0][0] as (state: WorkflowDraft["state"]) => WorkflowDraft["state"];
    expect(producer(workflow.state).strategyOptions).toEqual({
      futureOption: { preserve: true },
      incidentStrategy: { alias: "Fault", version: "1" },
      persistenceMode: "Ephemeral"
    });
  });

  it("removes the persistence mode when the host default is chosen", () => {
    const workflow = draft();
    workflow.state.strategyOptions = { futureOption: 1, persistenceMode: "Durable" };
    const onStateChange = vi.fn();
    const container = render(
      <WorkflowPropertiesView details={details()} draft={workflow} context={rejectingContext} onStateChange={onStateChange} onDefinitionMetaChange={vi.fn()} />
    );

    const select = container.querySelector<HTMLSelectElement>("#wf-persistence-mode")!;
    expect(select.value).toBe("Durable");
    expect(container.querySelector("#wf-persistence-mode-help")?.textContent).toContain("Saves after every activity");
    setSelectValue(select, "");

    const producer = onStateChange.mock.calls[0][0] as (state: WorkflowDraft["state"]) => WorkflowDraft["state"];
    expect(producer(workflow.state).strategyOptions).toEqual({ futureOption: 1 });
  });

  it.each(["Coalesced", "balanced"])("shows the unrecognized stored mode %s and keeps it until another is chosen", storedMode => {
    const workflow = draft();
    workflow.state.strategyOptions = { persistenceMode: storedMode };
    const onStateChange = vi.fn();
    const container = render(
      <WorkflowPropertiesView details={details()} draft={workflow} context={rejectingContext} onStateChange={onStateChange} onDefinitionMetaChange={vi.fn()} />
    );

    const select = container.querySelector<HTMLSelectElement>("#wf-persistence-mode")!;
    expect(select.value).toBe(storedMode);
    const stored = [...select.options].find(option => option.value === storedMode)!;
    expect(stored.disabled).toBe(true);
    expect(stored.textContent).toBe(`${storedMode} (unrecognized)`);
    expect(onStateChange).not.toHaveBeenCalled();
  });

  it.each([
    ["turns value recording on", {}, "checkbox", null, { futureOption: 1, valueRecording: {} }],
    ["turns value recording off", { valueRecording: { retentionDays: 7 } }, "checkbox", null, { futureOption: 1 }],
    ["limits the days that values are kept", { valueRecording: {} }, "number", "7", { futureOption: 1, valueRecording: { retentionDays: 7 } }],
    ["returns to the host's period", { valueRecording: { retentionDays: 7 } }, "number", "", { futureOption: 1, valueRecording: {} }]
  ])("%s", (_name, stored, type, entered, expected) => {
    const workflow = draft();
    workflow.state.strategyOptions = { futureOption: 1, ...stored };
    const onStateChange = vi.fn();
    const container = render(
      <WorkflowPropertiesView details={details()} draft={workflow} context={rejectingContext} onStateChange={onStateChange} onDefinitionMetaChange={vi.fn()} />
    );

    const input = container.querySelector<HTMLInputElement>(`input[type='${type}']`)!;
    if (entered === null) click(input);
    else setInputValue(input, entered);

    const producer = onStateChange.mock.calls[0][0] as (state: WorkflowDraft["state"]) => WorkflowDraft["state"];
    expect(producer(workflow.state).strategyOptions).toEqual(expected);
  });

  it("ignores a number of days that publishing would refuse", () => {
    const workflow = draft();
    workflow.state.strategyOptions = { valueRecording: {} };
    const onStateChange = vi.fn();
    const container = render(
      <WorkflowPropertiesView details={details()} draft={workflow} context={rejectingContext} onStateChange={onStateChange} onDefinitionMetaChange={vi.fn()} />
    );

    setInputValue(container.querySelector<HTMLInputElement>("input[type='number']")!, "0");

    expect(onStateChange).not.toHaveBeenCalled();
  });

  it("stores the chosen activation strategy and keeps the sibling strategy options", async () => {
    const workflow = draft();
    workflow.state.strategyOptions = { persistenceMode: "Durable" };
    const getJson = vi.fn(async (path: string) => path === "/capabilities"
      ? { capabilities: [{ id: "elsa.api.runtime", contractVersion: "1", links: [{ rel: "runtime-activation-strategies", href: "strategies" }] }] }
      : { items: [{ alias: "Singleton", displayName: "Singleton", description: "One run.", requiresCorrelationId: false }] });
    const context = { baseUrl: "test://activation-strategy", http: { getJson } } as never;
    const onStateChange = vi.fn();
    const container = render(<WorkflowPropertiesView details={details()} draft={workflow} context={context} onStateChange={onStateChange} onDefinitionMetaChange={vi.fn()} />);

    await vi.waitFor(() => expect(container.querySelector("#wf-activation-strategy")).not.toBeNull());
    setSelectValue(container.querySelector<HTMLSelectElement>("#wf-activation-strategy")!, "Singleton");

    const producer = onStateChange.mock.calls[0][0] as (state: WorkflowDraft["state"]) => WorkflowDraft["state"];
    expect(producer(workflow.state)).toEqual({
      ...workflow.state,
      strategyOptions: { persistenceMode: "Durable", activationStrategyType: "Singleton" }
    });
  });

  it("pins the exact advertised incident strategy while preserving sibling strategy options", async () => {
    const workflow = draft();
    workflow.state.strategyOptions = {
      activationStrategyType: "Singleton",
      futureOption: { preserve: true },
      incidentStrategy: null
    };
    const { context } = incidentStrategyContext("incident-strategies", () => ({
      items: [{
        alias: "Acme.Operations.Review",
        version: "2026.07",
        displayName: "Operations review",
        description: "Keeps the incident blocking for review."
      }],
      defaultStrategy: { alias: "Fault", version: "1" }
    }));
    const onStateChange = vi.fn();
    const container = render(
      <WorkflowPropertiesView
        details={details()}
        draft={workflow}
        context={context}
        onStateChange={onStateChange}
        onDefinitionMetaChange={vi.fn()}
      />
    );

    await vi.waitFor(() => expect(container.querySelector("#wf-incident-strategy")).not.toBeNull());
    const select = container.querySelector<HTMLSelectElement>("#wf-incident-strategy")!;
    const reviewOption = [...select.options].find(option => option.textContent?.includes("Operations review"))!;
    setSelectValue(select, reviewOption.value);

    const producer = onStateChange.mock.calls[0][0] as (state: WorkflowDraft["state"]) => WorkflowDraft["state"];
    expect(producer(workflow.state).strategyOptions).toEqual({
      activationStrategyType: "Singleton",
      futureOption: { preserve: true },
      incidentStrategy: { alias: "Acme.Operations.Review", version: "2026.07" }
    });
  });

  it("uses null for host-default inheritance without losing sibling strategy options", async () => {
    const workflow = draft();
    workflow.state.strategyOptions = {
      activationStrategyType: "Singleton",
      incidentStrategy: { alias: "Fault", version: "1" }
    };
    const { context } = incidentStrategyContext("host-default", () => ({
      items: [{ alias: "Fault", version: "1", displayName: "Fault" }],
      defaultStrategy: { alias: "Fault", version: "1" }
    }));
    const onStateChange = vi.fn();
    const container = render(
      <WorkflowPropertiesView
        details={details()}
        draft={workflow}
        context={context}
        onStateChange={onStateChange}
        onDefinitionMetaChange={vi.fn()}
      />
    );

    await vi.waitFor(() => expect(container.querySelector("#wf-incident-strategy")).not.toBeNull());
    setSelectValue(container.querySelector<HTMLSelectElement>("#wf-incident-strategy")!, "");

    const producer = onStateChange.mock.calls[0][0] as (state: WorkflowDraft["state"]) => WorkflowDraft["state"];
    expect(producer(workflow.state).strategyOptions).toEqual({
      activationStrategyType: "Singleton",
      incidentStrategy: null
    });
  });

  it("keeps an unresolved exact strategy reference selected and disabled", async () => {
    const workflow = draft();
    workflow.state.strategyOptions = {
      incidentStrategy: { alias: "Acme.Missing", version: "legacy-v2" }
    };
    const { context } = incidentStrategyContext("unresolved-strategy", () => ({
      items: [{ alias: "Fault", version: "1", displayName: "Fault" }],
      defaultStrategy: { alias: "Fault", version: "1" }
    }));
    const onStateChange = vi.fn();
    const container = render(
      <WorkflowPropertiesView
        details={details()}
        draft={workflow}
        context={context}
        onStateChange={onStateChange}
        onDefinitionMetaChange={vi.fn()}
      />
    );

    await vi.waitFor(() => expect(container.querySelector("#wf-incident-strategy")).not.toBeNull());
    const select = container.querySelector<HTMLSelectElement>("#wf-incident-strategy")!;
    const unresolved = [...select.options].find(option => option.textContent?.includes("Acme.Missing / legacy-v2"));
    expect(unresolved).toMatchObject({ disabled: true, selected: true });
    expect(container.textContent).toContain("is kept until you choose another option");
    expect(onStateChange).not.toHaveBeenCalled();
  });

  it("uses concise strategy names and identifies the effective host default", async () => {
    const { context } = incidentStrategyContext("friendly-strategies", () => ({
      items: [
        { alias: "ContinueWithIncidents", version: "1", displayName: "Continue with incidents", description: "Continues the workflow and records the incident." },
        { alias: "Fault", version: "1", displayName: "Fault", description: "Faults the workflow." }
      ],
      defaultStrategy: { alias: "Fault", version: "1" }
    }));
    const container = render(<WorkflowPropertiesView details={details()} draft={draft()} context={context} onStateChange={vi.fn()} onDefinitionMetaChange={vi.fn()} />);
    await vi.waitFor(() => expect(container.querySelector("#wf-incident-strategy")).not.toBeNull());
    const select = container.querySelector<HTMLSelectElement>("#wf-incident-strategy")!;
    expect([...select.options].map(option => option.textContent?.trim())).toEqual([
      "Use host default (Fault)", "Continue with incidents", "Fault"
    ]);
    expect(container.querySelector("#wf-incident-strategy-help")?.textContent).toBe("Faults the workflow.");
  });

  it.each([false, true])("disambiguates identical display names with different aliases: %s", async differentAliases => {
    const workflow = draft();
    const { context } = incidentStrategyContext(`ambiguous-strategies-${differentAliases}`, () => ({
      items: [
        { alias: "Acme.Review", version: "1", displayName: "Review" },
        { alias: differentAliases ? "Contoso.Review" : "Acme.Review", version: "2", displayName: "Review" }
      ],
      defaultStrategy: { alias: "Acme.Review", version: "1" }
    }));
    const onStateChange = vi.fn();
    const container = render(<WorkflowPropertiesView details={details()} draft={workflow} context={context} onStateChange={onStateChange} onDefinitionMetaChange={vi.fn()} />);
    await vi.waitFor(() => expect(container.querySelector("#wf-incident-strategy")).not.toBeNull());
    const select = container.querySelector<HTMLSelectElement>("#wf-incident-strategy")!;
    expect([...select.options].slice(1).map(option => option.textContent?.trim())).toEqual(differentAliases
      ? ["Review (Acme.Review, version 1)", "Review (Contoso.Review, version 2)"]
      : ["Review (version 1)", "Review (version 2)"]);
    setSelectValue(select, select.options[2].value);
    const producer = onStateChange.mock.calls[0][0] as (state: WorkflowDraft["state"]) => WorkflowDraft["state"];
    expect(producer(workflow.state).strategyOptions).toMatchObject({
      incidentStrategy: { alias: differentAliases ? "Contoso.Review" : "Acme.Review", version: "2" }
    });
  });

  it("resolves aliases case-insensitively without rewriting the stored reference", async () => {
    const workflow = draft();
    workflow.state.strategyOptions = {
      incidentStrategy: { alias: "fault", version: "1" }
    };
    const { context } = incidentStrategyContext("case-insensitive-strategy", () => ({
      items: [{ alias: "Fault", version: "1", displayName: "Fault", description: "Stops the workflow at the faulting activity." }],
      defaultStrategy: { alias: "Fault", version: "1" }
    }));
    const onStateChange = vi.fn();
    const container = render(
      <WorkflowPropertiesView
        details={details()}
        draft={workflow}
        context={context}
        onStateChange={onStateChange}
        onDefinitionMetaChange={vi.fn()}
      />
    );

    await vi.waitFor(() => expect(container.querySelector("#wf-incident-strategy")).not.toBeNull());
    const select = container.querySelector<HTMLSelectElement>("#wf-incident-strategy")!;
    expect(select.selectedOptions[0]?.textContent).toBe("Fault");
    expect([...select.options].some(option => option.textContent?.includes("(unresolved)"))).toBe(false);
    expect(select.labels[0]?.textContent).toBe("Incident strategy");
    expect(container.querySelector(`#${select.getAttribute("aria-describedby")}`)?.textContent)
      .toContain("Stops the workflow at the faulting activity.");
    expect(onStateChange).not.toHaveBeenCalled();
  });

  it("shows the stored reference without mutating it while discovery is loading", async () => {
    const workflow = draft();
    workflow.state.strategyOptions = {
      incidentStrategy: { alias: "Acme.Operations.Review", version: "2026.07" }
    };
    const pendingCatalog = new Promise<never>(() => {});
    const { context, getJson } = incidentStrategyContext("loading-strategies", () => pendingCatalog);
    const onStateChange = vi.fn();
    const container = render(
      <WorkflowPropertiesView
        details={details()}
        draft={workflow}
        context={context}
        onStateChange={onStateChange}
        onDefinitionMetaChange={vi.fn()}
      />
    );

    await vi.waitFor(() => expect(getJson).toHaveBeenCalledWith("/publishing/incident-strategies"));
    expect(container.textContent).toContain("Loading incident strategies");
    expect(container.textContent).toContain("Acme.Operations.Review / 2026.07");
    expect(onStateChange).not.toHaveBeenCalled();
  });

  it("does not probe a guessed incident-strategy route when the capability relation is unavailable", async () => {
    const workflow = draft();
    workflow.state.strategyOptions = {
      incidentStrategy: { alias: "Acme.Stored", version: "v3" }
    };
    const getJson = vi.fn(async (url: string) => url === "/capabilities"
      ? { capabilities: [{
          id: "elsa.api.expressions",
          contractVersion: "1",
          links: [{ rel: "variable-types", href: "expressions/variable-types" }]
        }] }
      : { items: [] });
    const onStateChange = vi.fn();
    const container = render(
      <WorkflowPropertiesView
        details={details()}
        draft={workflow}
        context={{ baseUrl: "test://strategies-unavailable", http: { getJson } } as never}
        onStateChange={onStateChange}
        onDefinitionMetaChange={vi.fn()}
      />
    );

    await vi.waitFor(() => expect(container.textContent).toContain("does not list its"));
    expect(container.textContent).toContain("Acme.Stored / v3");
    expect(getJson).not.toHaveBeenCalledWith(expect.stringContaining("incident-strategies"));
    expect(onStateChange).not.toHaveBeenCalled();
  });

  it("preserves the stored selection on request failure and retries discovery explicitly", async () => {
    const workflow = draft();
    workflow.state.strategyOptions = {
      incidentStrategy: { alias: "Acme.Stored", version: "v3" }
    };
    let catalogRequests = 0;
    const { context } = incidentStrategyContext("strategies-error", () => {
      catalogRequests += 1;
      if (catalogRequests === 1) throw new Error("Network unavailable");
      return {
        items: [{ alias: "Fault", version: "1", displayName: "Fault" }],
        defaultStrategy: { alias: "Fault", version: "1" }
      };
    });
    const onStateChange = vi.fn();
    const container = render(
      <WorkflowPropertiesView
        details={details()}
        draft={workflow}
        context={context}
        onStateChange={onStateChange}
        onDefinitionMetaChange={vi.fn()}
      />
    );

    await vi.waitFor(() => expect(container.querySelector("[role='alert']")).not.toBeNull());
    expect(container.textContent).toContain("Acme.Stored / v3");
    click(container.querySelector<HTMLButtonElement>("[role='alert'] button")!);
    await vi.waitFor(() => expect(container.querySelector("#wf-incident-strategy")).not.toBeNull());
    expect(catalogRequests).toBe(2);
    expect(onStateChange).not.toHaveBeenCalled();
  });

  it("keeps the stored selection intact when strategy discovery is permission-denied", async () => {
    const workflow = draft();
    workflow.state.strategyOptions = {
      incidentStrategy: { alias: "Acme.Restricted", version: "1" }
    };
    const { context } = incidentStrategyContext("strategies-forbidden", () => {
      throw Object.assign(new Error("Forbidden"), { status: 403 });
    });
    const onStateChange = vi.fn();
    const container = render(
      <WorkflowPropertiesView
        details={details()}
        draft={workflow}
        context={context}
        onStateChange={onStateChange}
        onDefinitionMetaChange={vi.fn()}
      />
    );

    await vi.waitFor(() => expect(container.querySelector("[role='alert']")).not.toBeNull());
    expect(container.textContent).toContain("Acme.Restricted / 1");
    expect(onStateChange).not.toHaveBeenCalled();
  });

  it("shows an explicit empty state without inventing selectable strategies", async () => {
    const { context } = incidentStrategyContext("strategies-empty", () => ({
      items: [],
      defaultStrategy: { alias: "Fault", version: "1" }
    }));
    const container = render(
      <WorkflowPropertiesView
        details={details()}
        draft={draft()}
        context={context}
        onStateChange={vi.fn()}
        onDefinitionMetaChange={vi.fn()}
      />
    );

    await vi.waitFor(() => expect(container.textContent).toContain("This host lists no incident strategies"));
    const select = container.querySelector<HTMLSelectElement>("#wf-incident-strategy")!;
    expect([...select.options].map(option => option.textContent)).toEqual([
      "Use host default"
    ]);
  });

  it.each([false, true])("keeps metadata ahead of late organization controls when readOnly is %s", readOnly => {
    const definition = details();
    const workflow = draft();
    const onStateChange = vi.fn();
    const onDefinitionMetaChange = vi.fn();
    const properties = (organization?: React.ReactNode) => (
      <WorkflowPropertiesView details={definition} draft={workflow} context={rejectingContext} readOnly={readOnly}
        onStateChange={onStateChange} onDefinitionMetaChange={onDefinitionMetaChange} organization={organization} />
    );
    const container = render(properties());
    const name = container.querySelector<HTMLInputElement>("#wf-def-name")!;
    const description = container.querySelector<HTMLTextAreaElement>("#wf-def-description")!;
    const persistence = container.querySelector<HTMLSelectElement>("#wf-persistence-mode")!;
    if (!readOnly) description.focus();

    flushSync(() => active!.root.render(properties(
      <section aria-label="Workflow organization"><button type="button">Tags</button></section>
    )));

    const editTags = container.querySelector<HTMLButtonElement>("[aria-label='Workflow organization'] button")!;
    expect(container.querySelector("#wf-def-name")).toBe(name);
    expect(container.querySelector("#wf-def-description")).toBe(description);
    expect(name.compareDocumentPosition(description) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(description.compareDocumentPosition(editTags) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(name.matches(":disabled")).toBe(readOnly);
    expect(description.matches(":disabled")).toBe(readOnly);
    expect(persistence.matches(":disabled")).toBe(readOnly);
    expect(editTags.matches(":disabled")).toBe(false);
    if (!readOnly) expect(document.activeElement).toBe(description);
  });

  it("commits a name edit through the metadata handler on blur", () => {
    const onDefinitionMetaChange = vi.fn();
    const container = render(
      <WorkflowPropertiesView details={details()} draft={draft()} context={rejectingContext} onStateChange={vi.fn()} onDefinitionMetaChange={onDefinitionMetaChange} />
    );

    const nameInput = container.querySelector<HTMLInputElement>("input[aria-label='Workflow name']")!;
    expect(nameInput.value).toBe("My WF");
    setInputValue(nameInput, "Renamed WF");
    flushSync(() => nameInput.dispatchEvent(new FocusEvent("focusout", { bubbles: true })));

    expect(onDefinitionMetaChange).toHaveBeenCalledWith({ name: "Renamed WF" });
  });
});
