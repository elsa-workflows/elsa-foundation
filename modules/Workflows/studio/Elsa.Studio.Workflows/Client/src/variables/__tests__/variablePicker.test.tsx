import { useState } from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { toVisibleGraphVariable } from "../../activity-definitions/graph/ActivityGraphImplementationEditor";
import type { DeclarationOptions } from "../../declarations/useDeclarationOptions";
import type { ArgumentType, VariableDefinition } from "../../workflow-model/workflowTypes";
import { variableKey } from "../scopedVariables";
import { convertibleValue, VariableCreationContext, variableTypeFor, type VariableValue } from "../variableCreation";
import { VariablePicker, type PickedVariable } from "../VariablePicker";
import { chosenVariable, offeredVariables, pickVariable, variableField } from "./pickVariable";

const options: DeclarationOptions = {
  types: [{ value: "Boolean", label: "Boolean" }, { value: "Int32", label: "Integer" }, { value: "String", label: "String" }, { value: "Any", label: "JSON" }],
  collectionKindsFor: () => ["Single", "Array", "List"],
  editorFor: () => "text",
  storageFor: () => [],
  storageStatus: "ready"
};
const type = (alias: string, collectionKind: ArgumentType["collectionKind"] = "Single"): ArgumentType => ({ alias, collectionKind });
const local = { referenceKey: "local", name: "Local", scopeId: "loop", isWorkflowScope: false, type: type("String") };
const total = { referenceKey: "total", name: "Total", scopeId: "workflow", isWorkflowScope: true, type: type("Int32") };

let root: Root;
let container: HTMLElement;
beforeEach(() => {
  container = document.body.appendChild(document.createElement("div"));
  root = createRoot(container);
});
afterEach(() => {
  flushSync(() => root.unmount());
  container.remove();
});

function render({ value, canCreate = true, status = "ready" }: { value?: VariableValue; canCreate?: boolean; status?: "ready" | "loading" } = {}) {
  const add = vi.fn<(variable: VariableDefinition) => void>();
  const onSelect = vi.fn<(variable: PickedVariable | null) => void>();
  function Step() {
    const [selected, setSelected] = useState("");
    return <VariableCreationContext.Provider value={canCreate ? { options, names: ["Total", "Hidden"], add } : null}>
      <VariablePicker label="Capture into" variables={[total, local]} unfit={[{ ...local, name: "Flag", type: type("Boolean") }]} value={value} status={status} selected={selected} clearLabel="Not captured" onSelect={variable => {
        onSelect(variable);
        setSelected(variable ? variableKey(variable.referenceKey, variable.scopeId) : "");
      }} />
    </VariableCreationContext.Provider>;
  }
  flushSync(() => root.render(<Step />));
  return { add, onSelect };
}

const search = () => document.querySelector<HTMLInputElement>('[role="dialog"] [role="combobox"]')!;
function typeName(text: string) {
  offeredVariables(container);
  Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(search(), text);
  flushSync(() => search().dispatchEvent(new Event("input", { bubbles: true })));
}
const offered = () => offeredVariables(container).map(option => option.textContent);

describe("the variable picker", () => {
  it("creates a variable of the type that the step needs and chooses it", () => {
    const { add, onSelect } = render({ value: convertibleValue("System.Int32") });
    typeName("Count");
    expect(offered()).toEqual(["New variable “Count” Integer"]);
    flushSync(() => search().dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })));

    const variable = add.mock.calls[0][0];
    expect(variable).toMatchObject({ name: "Count", type: type("Int32"), default: null });
    expect(onSelect).toHaveBeenCalledWith({ referenceKey: variable.referenceKey, scopeId: "workflow", name: "Count" });
    expect(chosenVariable(container)).toBe("Count");
    expect(document.activeElement).toBe(variableField(container));
    expect(container.textContent).toContain("Created Count as Integer.");
  });

  it("offers no new variable for a name that is taken, also where that variable is not offered", () => {
    render();
    typeName("total");
    expect(offered()).toEqual(["Total Integer"]);
    typeName("local");
    expect(offered()).toEqual(["Local String · container"]);
    typeName("flag");
    expect(offered()).toEqual([]);
    typeName("hidden");
    expect(offered()).toEqual([]);
    expect(document.querySelector('[role="dialog"]')?.textContent).toContain("That name is taken");
  });

  it("puts what Enter chooses first: a variable that starts with the text, or else a new one", () => {
    render();
    typeName("to");
    expect(offered()).toEqual(["Total Integer", "New variable “to” String"]);
    typeName("tal");
    expect(offered()).toEqual(["New variable “tal” String", "Total Integer"]);
  });

  it("only finds variables where a step can't create one", () => {
    render({ canCreate: false });
    typeName("Count");
    expect(offered()).toEqual([]);
    expect(document.querySelector('[role="dialog"]')?.textContent).toContain("No variable with that name.");
  });

  it("goes back to no variable", () => {
    const { onSelect } = render();
    pickVariable(container, "Total");
    pickVariable(container, "Not captured");
    expect(onSelect).toHaveBeenLastCalledWith(null);
  });

  // Spec 1244 US4 AS1: a Set in a reusable activity's body targets the activity's own variables, addressed as scope
  // `workflow` (placement remaps them to the placed graph).
  it("addresses a reusable activity's own variables as those of the outermost scope", () => {
    expect(toVisibleGraphVariable({ referenceKey: "draft", name: "Draft", type: type("String") }))
      .toEqual([{ referenceKey: "draft", name: "Draft", scopeId: "workflow", isWorkflowScope: true, type: type("String") }]);
  });
});

describe("the type of a new variable", () => {
  it.each([
    ["System.Boolean", null, type("Boolean")],
    ["Int32?", null, type("Int32")],
    ["System.Text.Json.JsonElement?", null, type("Any")],
    ["System.Object", null, type("Any")],
    ["String", "List", type("String", "List")],
    ["String", "Array", type("String", "Array")],
    ["Contoso.Order", null, null]
  ])("for %s (%s)", (typeName, collectionKind, expected) => {
    expect(variableTypeFor(convertibleValue(typeName, collectionKind), options)).toEqual(expected);
  });

  it("is text where any type will do", () => expect(variableTypeFor(undefined, options)).toEqual(type("String")));
});
