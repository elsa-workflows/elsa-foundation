import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, describe, expect, it, onTestFinished, vi } from "vitest";
import { javaScriptLanguageAdapter, StudioCodeEditor } from "@elsa-workflows/studio-code-editor";
import { StudioField } from "@elsa-workflows/studio-ui";
import type {
  StudioActivityDescriptor,
  StudioActivityInputDescriptor,
  StudioActivityPropertyEditorContribution,
  StudioExpressionAuthoringContext,
  StudioExpressionDocument,
  StudioExpressionDescriptor,
  StudioExpressionEditorContribution,
  StudioExpressionToolingClient,
  StudioExpressionToolingResult,
  StudioExpressionValidationResult
} from "@elsa-workflows/studio-sdk";
import { builtInPropertyEditors } from "../../../../../../../../studio/src/essentials/Elsa.Studio.Hosting/Client/src/app/propertyEditors";
import { InputDrafts, InputDraftsProvider } from "../inputDrafts";
import { ActivityPropertiesPanel } from "../ActivityPropertiesPanel";
import { createObjectExpressionEditorContribution } from "../../expressions/objectExpressionEditor";
import { canonicalizeStateForWire, expandStateFromWire } from "../../workflow-model/activityInputWire";
import type { ActivityNode, WorkflowDefinitionState } from "../../workflow-model/workflowTypes";
import { chooseFieldAction, fieldAction } from "../../__tests__/fieldMenu";
import { fieldMenuTrigger } from "../FieldMenu";

let active: { root: Root; container: HTMLElement } | null = null;
// Replaces the rendered activity from outside the panel, as an undo or selecting another activity does.
const noRenderedPanel = () => {
  throw new Error("No panel is rendered.");
};
let replaceActivity: (next: ActivityNode) => void = noRenderedPanel;
let replaceDraftId: (next: string) => void = noRenderedPanel;
let replaceEditors: (next: StudioActivityPropertyEditorContribution[]) => void = noRenderedPanel;
let replaceReadOnly: (next: boolean) => void = noRenderedPanel;
let requestInputFocus: (key: string | undefined, request: number | undefined) => void = noRenderedPanel;

const backendExpressionDescriptors: StudioExpressionDescriptor[] = [
  { type: "Literal", displayName: "Literal", editingMode: "literal" },
  { type: "JavaScript", displayName: "JavaScript", editingMode: "text" },
  { type: "Liquid", displayName: "Liquid", editingMode: "text" },
  { type: "Object", displayName: "Object", editingMode: "structured" },
  { type: "Variable", displayName: "Variable", editingMode: "reference" },
  { type: "Input", displayName: "Input", editingMode: "reference" }
];

function unmountActivePanel() {
  if (!active) return;
  const mounted = active;
  flushSync(() => mounted.root.unmount());
  mounted.container.remove();
  active = null;
}

let inputDrafts = new InputDrafts();

afterEach(() => {
  inputDrafts = new InputDrafts();
  replaceActivity = noRenderedPanel;
  replaceDraftId = noRenderedPanel;
  replaceEditors = noRenderedPanel;
  replaceReadOnly = noRenderedPanel;
  requestInputFocus = noRenderedPanel;
  unmountActivePanel();
});

function renderPanel(
  inputs: StudioActivityInputDescriptor[],
  options: {
    customProperties?: Record<string, unknown>;
    activity?: ActivityNode;
    editors?: StudioActivityPropertyEditorContribution[];
    expressionEditors?: StudioExpressionEditorContribution[];
    expressionTooling?: StudioExpressionToolingClient;
    workflowState?: WorkflowDefinitionState;
    expressionDescriptors?: StudioExpressionDescriptor[];
    expressionDescriptorStatus?: "loading" | "ready" | "failed";
    draftId?: string;
    strictMode?: boolean;
    readOnly?: boolean;
    focusInputKey?: string;
    focusInputRequest?: number;
    onRetryDescriptors?(): void;
    onChange?(activity: ActivityNode): void;
    updateActivity?: boolean;
  } = {}
) {
  const container = document.createElement("div");
  // Embedded authoring surfaces supply a scoped token root that also owns their overlays.
  container.className = "wf-tokens";
  document.body.appendChild(container);
  const root = createRoot(container);
  const descriptor: StudioActivityDescriptor = {
    typeName: "TestActivity",
    inputs,
    outputs: [],
    ports: [],
    customProperties: options.customProperties
  };
  const initialActivity = options.activity ?? activity();
  const visibleVariables: React.ComponentProps<typeof ActivityPropertiesPanel>["visibleVariables"] = [];

  function Harness() {
    const [currentActivity, setCurrentActivity] = React.useState(initialActivity);
    const [currentDraftId, setCurrentDraftId] = React.useState(options.draftId);
    const [currentEditors, setCurrentEditors] = React.useState(options.editors ?? []);
    const [readOnly, setReadOnly] = React.useState(options.readOnly ?? false);
    const [focus, setFocus] = React.useState({ key: options.focusInputKey, request: options.focusInputRequest });
    const optionsRef = React.useRef(options);
    optionsRef.current = options;
    replaceActivity = setCurrentActivity;
    replaceDraftId = setCurrentDraftId;
    replaceEditors = setCurrentEditors;
    replaceReadOnly = setReadOnly;
    requestInputFocus = (key, request) => setFocus({ key, request });
    const handleChange = React.useCallback((nextActivity: ActivityNode) => {
      optionsRef.current.onChange?.(nextActivity);
      if (optionsRef.current.updateActivity !== false) setCurrentActivity(nextActivity);
    }, []);
    const panel = (
      <ActivityPropertiesPanel
        readOnly={readOnly}
        draftId={currentDraftId}
        activity={currentActivity}
        descriptor={descriptor}
        editors={currentEditors}
        expressionEditors={options.expressionEditors ?? []}
        expressionTooling={options.expressionTooling}
        workflowState={options.workflowState}
        expressionDescriptors={options.expressionDescriptors ?? backendExpressionDescriptors}
        expressionDescriptorStatus={options.expressionDescriptorStatus ?? "ready"}
        onRetryDescriptors={options.onRetryDescriptors}
        focusInputKey={focus.key}
        focusInputRequest={focus.request}
        descriptorStatus="ready"
        visibleVariables={visibleVariables}
        scopeStatus="ready"
        onChange={handleChange}
      />
    );
    return options.strictMode ? <React.StrictMode>{panel}</React.StrictMode> : panel;
  }

  flushSync(() => root.render(<InputDraftsProvider value={inputDrafts}><Harness /></InputDraftsProvider>));
  active = { root, container };
  return container;
}

function activity(overrides: Record<string, unknown> = {}): ActivityNode {
  return {
    nodeId: "node-1",
    activityVersionId: "activity-1",
    inputs: [],
    outputs: [],
    ...overrides
  };
}

function input(name: string, overrides: Partial<StudioActivityInputDescriptor> = {}): StudioActivityInputDescriptor {
  return { name, displayName: name, typeName: "System.String", isWrapped: false, ...overrides };
}

function propertyLabels(container: HTMLElement) {
  return [...container.querySelectorAll(".wf-property-row[role='group']")].map(label => label.getAttribute("aria-label")?.replace(/ property$/, ""));
}

const jsonInput = () => input("Arguments", { referenceKey: "arguments", typeName: "System.Text.Json.JsonElement", collectionKind: "single", isWrapped: true });

it("edits JSON arguments without coercion and retains the last valid value on invalid input", () => {
  const descriptor = input("Arguments", {
    referenceKey: "arguments",
    typeName: "System.Text.Json.JsonElement",
    collectionKind: "single",
    isWrapped: true,
    defaultValue: {}
  });
  const onChange = vi.fn();
  const container = renderPanel([descriptor], {
    activity: activity({ arguments: { typeName: descriptor.typeName, expression: { type: "Literal", value: {} } } }),
    editors: builtInPropertyEditors,
    expressionEditors: [createObjectExpressionEditorContribution(() => builtInPropertyEditors)],
    onChange
  });
  const editor = container.querySelector<HTMLTextAreaElement>("textarea")!;
  expect(editor.value).toBe("{}");

  const authored = { text: "true", count: 2, enabled: false, items: [null, { nested: "value" }] };
  changeTextArea(editor, JSON.stringify(authored));
  expect(onChange.mock.lastCall?.[0].arguments.expression).toEqual({ type: "Object", value: JSON.stringify(authored) });
  changeTextArea(editor, '{"broken":');
  expect(editor.value).toBe('{"broken":');
  expect(container.querySelector("[role='alert']")?.textContent).toContain("Enter a valid JSON value.");
  expect(onChange).toHaveBeenCalledTimes(1);

  flushSync(() => replaceActivity({ ...onChange.mock.lastCall![0], other: "changed" }));
  expect(editor.value).toBe('{"broken":');
  expect(container.querySelector("[role='alert']")?.textContent).toContain("Enter a valid JSON value.");

  changeTextArea(editor, '"true"');
  expect(onChange.mock.lastCall?.[0].arguments.expression.value).toBe('"true"');
  changeTextArea(editor, "null");
  expect(onChange.mock.lastCall?.[0].arguments.expression.value).toBe("null");
  expect(editor.value).toBe("null");

  const saved = canonicalizeStateForWire({ rootActivity: onChange.mock.calls[0][0] } as WorkflowDefinitionState);
  const restored = expandStateFromWire(saved).rootActivity!;
  unmountActivePanel();
  const reopened = renderPanel([descriptor], { activity: restored, editors: builtInPropertyEditors });
  expect(JSON.parse(reopened.querySelector<HTMLTextAreaElement>("textarea")!.value)).toEqual(authored);
});

it.each(["{}", "[]", '"true"', "42", "true", "null", '{"large":9007199254740993,"tiny":1e-400}'])("round-trips JSON argument %s through the wire", json => {
  const descriptor = jsonInput();
  const onChange = vi.fn();
  const container = renderPanel([descriptor], {
    activity: activity({ arguments: { typeName: descriptor.typeName, expression: { type: "Literal", value: { before: 1 } } } }),
    editors: builtInPropertyEditors,
    onChange
  });
  changeTextArea(container.querySelector<HTMLTextAreaElement>("textarea")!, json);
  const saved = canonicalizeStateForWire({ rootActivity: onChange.mock.lastCall![0] } as WorkflowDefinitionState);
  expect(saved.rootActivity!.inputs).toEqual([{ referenceKey: "arguments", value: { expressionType: "Object", value: json } }]);
  const restored = expandStateFromWire(saved).rootActivity!;
  unmountActivePanel();
  const reopened = renderPanel([descriptor], { activity: restored, editors: builtInPropertyEditors });
  expect(reopened.querySelector<HTMLTextAreaElement>("textarea")!.value).toBe(json);
});

it("keeps malformed stored Object JSON editable and does not replace a contributed JSON editor", () => {
  const descriptor = jsonInput();
  const node = activity({ arguments: { typeName: descriptor.typeName, expression: { type: "Object", value: '{"bad":' } } });
  const onChange = vi.fn();
  const container = renderPanel([descriptor], { activity: node, editors: builtInPropertyEditors, onChange });
  expect(container.querySelector<HTMLTextAreaElement>("textarea")?.value).toBe('{"bad":');
  expect(container.querySelector("[role='alert']")?.textContent).toContain("Enter a valid JSON value.");
  expect(onChange).not.toHaveBeenCalled();
  unmountActivePanel();
  const custom: StudioActivityPropertyEditorContribution = {
    id: "custom.json", supports: () => true, component: () => <div>Custom JSON editor</div>
  };
  const customPanel = renderPanel([descriptor], { activity: activity(), editors: [custom] });
  expect(customPanel.textContent).toContain("Custom JSON editor");
});

it("leaves an emptied JSON input unset, so that its default applies again", () => {
  const descriptor = input("Arguments", { referenceKey: "arguments", typeName: "System.Text.Json.JsonElement", collectionKind: "single", isWrapped: true, defaultValue: {} });
  const onChange = vi.fn();
  const container = renderPanel([descriptor], { activity: activity(), editors: builtInPropertyEditors, onChange });
  const editor = container.querySelector<HTMLTextAreaElement>("textarea")!;
  expect(editor.value).toBe("");
  expect(editor.placeholder).toBe("{}");
  changeTextArea(editor, '{"a":1}');
  changeTextArea(editor, "");
  expect(onChange.mock.lastCall?.[0]).not.toHaveProperty("arguments");
  expect(editor.value).toBe("");
});

it("keeps the sensitivity mark of an emptied JSON input", () => {
  const onChange = vi.fn();
  const container = renderPanel([jsonInput()], {
    activity: activity({ arguments: { typeName: jsonInput().typeName, expression: { type: "Object", value: "{}" }, argumentExtras: { isSensitive: true } } }),
    editors: builtInPropertyEditors,
    onChange
  });
  changeTextArea(container.querySelector("textarea")!, "");
  expect(container.querySelector("textarea")!.value).toBe("");
  expect(onChange.mock.lastCall?.[0].arguments).toMatchObject({ expression: { type: "Literal", value: null }, argumentExtras: { isSensitive: true } });
});

it("leaves a JSON input without a value when an empty expression is switched to Literal", () => {
  const onChange = vi.fn();
  const container = renderPanel([jsonInput()], {
    activity: activity({ arguments: { typeName: jsonInput().typeName, expression: { type: "JavaScript", value: "" }, argumentExtras: { isSensitive: null, storageDriverType: null } } }),
    editors: builtInPropertyEditors,
    onChange
  });
  flushSync(() => container.querySelector<HTMLButtonElement>(".wf-syntax-picker-trigger")!.click());
  flushSync(() => [...document.querySelectorAll<HTMLElement>("[role='option']")].find(option => option.textContent === "Literal")!.click());
  expect(onChange.mock.lastCall?.[0]).not.toHaveProperty("arguments");
  expect(container.querySelector("textarea")!.placeholder).toBe("Enter JSON");
});

it("carries text that isn't JSON into an expression", () => {
  const onChange = vi.fn();
  const container = renderPanel([jsonInput()], { activity: activity(), editors: builtInPropertyEditors, onChange });
  changeTextArea(container.querySelector("textarea")!, "customer.id + 1");
  expect(onChange).not.toHaveBeenCalled();
  flushSync(() => container.querySelector<HTMLButtonElement>(".wf-syntax-picker-trigger")!.click());
  const syntaxes = [...document.querySelectorAll<HTMLElement>("[role='option']")];
  expect(syntaxes.map(option => option.textContent)).not.toContain("Object");
  flushSync(() => syntaxes.find(option => option.textContent!.includes("JavaScript"))!.click());
  expect(onChange.mock.lastCall?.[0].arguments.expression).toEqual({ type: "JavaScript", value: "customer.id + 1" });
});

it("masks a sensitive JSON input and still offers its syntaxes", () => {
  const container = renderPanel([{ ...jsonInput(), isSensitive: true }], {
    activity: activity({ arguments: { typeName: jsonInput().typeName, expression: { type: "Object", value: '{"key":"hunter2"}' } } }),
    editors: builtInPropertyEditors
  });
  expect(container.innerHTML).not.toContain("hunter2");
  expect(container.querySelector("textarea")).toBeNull();
  expect(container.querySelector(".wf-syntax-picker-trigger")).not.toBeNull();
});

it("edits a JSON input in the expanded editor", () => {
  const onChange = vi.fn();
  const container = renderPanel([jsonInput()], { activity: activity(), editors: builtInPropertyEditors, onChange });
  flushSync(() => container.querySelector<HTMLButtonElement>("[aria-label='Open expanded Arguments editor']")!.click());
  const dialog = document.querySelector("[role='dialog']")!;
  changeTextArea(dialog.querySelector("textarea")!, "[1]");
  expect(onChange.mock.lastCall?.[0].arguments.expression).toEqual({ type: "Object", value: "[1]" });
  expect(container.querySelector("textarea")!.value).toBe("[1]");
});

it("takes the text of a multi-line JSON input as it is typed", () => {
  const descriptor = input("Body", { referenceKey: "body", typeName: "System.Text.Json.JsonElement?", collectionKind: "Single", uiHint: "multiline", isWrapped: true });
  const onChange = vi.fn();
  const container = renderPanel([descriptor], { activity: activity(), editors: builtInPropertyEditors, onChange });
  changeTextArea(container.querySelector<HTMLTextAreaElement>("textarea[aria-label='Body']")!, '{"id":\n1}');
  expect(onChange.mock.lastCall?.[0].body.expression).toEqual({ type: "Literal", value: '{"id":\n1}' });
});

it("retains a restored invalid JSON draft when another property changes", () => {
  const descriptor = jsonInput();
  const node = activity({ arguments: { typeName: descriptor.typeName, expression: { type: "Object", value: "{}" } } });
  const first = renderPanel([descriptor], { activity: node, editors: builtInPropertyEditors });
  changeTextArea(first.querySelector<HTMLTextAreaElement>("textarea")!, '{"unfinished":');
  unmountActivePanel();
  const reopened = renderPanel([descriptor], { activity: node, editors: builtInPropertyEditors });
  const editor = reopened.querySelector<HTMLTextAreaElement>("textarea")!;
  expect(editor.value).toBe('{"unfinished":');
  flushSync(() => replaceActivity({ ...node, other: "changed" }));
  expect(editor.value).toBe('{"unfinished":');
  expect(reopened.querySelector("[role='alert']")?.textContent).toContain("Enter a valid JSON value.");
});

it("focuses the input targeted by validation navigation", async () => {
  const container = renderPanel([input("Text", { referenceKey: "Text", isWrapped: false })], {
    focusInputKey: "Text",
    focusInputRequest: 1
  });
  const row = container.querySelector<HTMLElement>(".wf-property-row[role='group']")!;
  const field = row.querySelector<HTMLElement>("input:not(:disabled), textarea:not(:disabled), select:not(:disabled), [contenteditable='true']")!;

  await nextFrame();
  expect(document.activeElement).toBe(field);
});

describe("validation navigation to compact code editors", () => {
  const editor: StudioExpressionEditorContribution = {
    id: "compact-code",
    supports: context => context.syntax === "JavaScript",
    surfaces: {
      inline: props => <>
        <button type="button">Unrelated editor action</button>
        <input aria-label="Disabled editor control" disabled />
        <StudioCodeEditor
          document={{ uri: "elsa://validation-focus/text", language: "javascript", value: String(props.value) }}
          profile="compact"
          ariaLabel="Text JavaScript"
          languageAdapter={javaScriptLanguageAdapter}
          onExpand={props.onExpand}
          onChange={document => props.onChange(document.value)}
        />
      </>,
      expanded: props => <StudioCodeEditor
        document={{ uri: "elsa://validation-focus/text/expanded", language: "javascript", value: String(props.value) }}
        ariaLabel="Expanded Text JavaScript"
        focusOnMount
        languageAdapter={javaScriptLanguageAdapter}
        onChange={document => props.onChange(document.value)}
      />
    }
  };

  function navigateTo(source: string, focus: { key?: string; request?: number } = { key: "text", request: 1 }) {
    return renderPanel([input("Text", { referenceKey: "text", isWrapped: true })], {
      activity: activity({ text: { typeName: "System.String", expression: { type: "JavaScript", value: source } } }),
      expressionEditors: [editor],
      editors: [],
      focusInputKey: focus.key,
      focusInputRequest: focus.request
    });
  }

  it("activates and focuses the real single-line rich editor without choosing header or adornment controls", async () => {
    const container = navigateTo("return 1;");
    await vi.waitFor(() => {
      const richEditor = container.querySelector<HTMLElement>(".cm-content");
      expect(richEditor).not.toBeNull();
      expect(document.activeElement).toBe(richEditor);
    });
    expect(container.querySelector(".studio-code-editor-preview")).toBeNull();
    expect(document.querySelector(".wf-property-editor-dialog")).toBeNull();
  });

  it("focuses the multiline preview and opens the expanded editor only on activation", async () => {
    const container = navigateTo("const value = 1;\nreturn value;");
    const preview = container.querySelector<HTMLButtonElement>(".studio-code-editor-preview")!;
    await vi.waitFor(() => expect(document.activeElement).toBe(preview));
    expect(preview.tagName).toBe("BUTTON");
    expect(preview.type).toBe("button");
    expect(document.querySelector(".wf-property-editor-dialog")).toBeNull();
    // Native Enter/Space activation uses this button's click action; focus alone must not expand it.
    flushSync(() => preview.click());
    await vi.waitFor(() => {
      const expanded = document.querySelector<HTMLElement>(".wf-property-editor-dialog .cm-content");
      expect(expanded).not.toBeNull();
      expect(document.activeElement).toBe(expanded);
    });
  });

  it("honors a changed focus target on an otherwise unchanged mounted row", async () => {
    const container = navigateTo("return 1;", { request: 1 });
    await nextFrame();
    expect(container.querySelector(".studio-code-editor-preview")).not.toBeNull();
    flushSync(() => requestInputFocus("text", 1));
    await vi.waitFor(() => {
      const rich = container.querySelector<HTMLElement>(".cm-content");
      expect(rich).not.toBeNull();
      expect(document.activeElement).toBe(rich);
    });
  });

  it("honors another request for the same unchanged mounted input after focus leaves it", async () => {
    const container = navigateTo("return 1;", { key: "text" });
    await nextFrame();
    expect(container.querySelector(".studio-code-editor-preview")).not.toBeNull();
    for (const request of [1, 2]) {
      flushSync(() => requestInputFocus("text", request));
      await vi.waitFor(() => {
        const rich = container.querySelector<HTMLElement>(".cm-content");
        expect(rich).not.toBeNull();
        expect(document.activeElement).toBe(rich);
      });
      flushSync(() => container.querySelector<HTMLButtonElement>("button")!.focus());
      await vi.waitFor(() => expect(container.querySelector(".studio-code-editor-preview")).not.toBeNull());
    }
  });
});

it("commits related literal inputs atomically and refreshes contributed editors after a sibling edit", () => {
  const onChange = vi.fn();
  const editors: StudioActivityPropertyEditorContribution[] = [{ id: "form-pair", supportsValidationReporting: true, readsActivityContext: true,
    supports: descriptor => descriptor.name === "FormId", component: props => <button type="button" aria-label="Pin form" onClick={() => props.context.setLiteralInputs?.({ FormId: "purchase", FormVersion: "2" })}>{String(props.context.inputValues?.FormVersion ?? "unset")}</button>
  }];
  const container = renderPanel([input("FormId", { referenceKey: "FormId", isWrapped: true }), input("FormVersion", { referenceKey: "FormVersion", isWrapped: true })], { activity: activity(), editors, onChange });
  const button = container.querySelector<HTMLButtonElement>('button[aria-label="Pin form"]')!;
  flushSync(() => button.click());
  expect(onChange).toHaveBeenCalledTimes(1);
  expect(onChange.mock.calls[0][0].FormId.expression.value).toBe("purchase");
  expect(onChange.mock.calls[0][0].FormVersion.expression.value).toBe("2");
  expect([...container.querySelectorAll("button")].some(item => item.textContent === "2")).toBe(true);
});

it("refreshes a contributed editor when only a sibling literal input changes", async () => {
  const editors: StudioActivityPropertyEditorContribution[] = [{ id: "form-pair", supportsValidationReporting: true, readsActivityContext: true,
    supports: descriptor => descriptor.name === "FormId", component: props => <output aria-label="Pinned version">{String(props.context.inputValues?.FormVersion ?? "unset")}</output>
  }];
  const literal = (value: string) => ({ typeName: "System.String", expression: { type: "Literal", value } });
  const current = activity({ FormId: literal("purchase"), FormVersion: literal("1") });
  const container = renderPanel([input("FormId", { referenceKey: "FormId", isWrapped: true }), input("FormVersion", { referenceKey: "FormVersion", isWrapped: true })], { activity: current, editors });
  await nextFrame();
  expect(container.querySelector('[aria-label="Pinned version"]')?.textContent).toBe("1");
  flushSync(() => replaceActivity({ ...current, FormVersion: literal("2") }));
  await nextFrame();
  expect(container.querySelector('[aria-label="Pinned version"]')?.textContent).toBe("2");
});

describe("activity property organization", () => {
  it("groups adjacent editor rows under an accessible heading regardless of syntax or editability", () => {
    const propertyGroup = { id: "assignment", label: "Assignment", description: "Choose one person or one group." };
    const editors: StudioActivityPropertyEditorContribution[] = [
      {
        id: "assignment.assignee",
        propertyGroup,
        supports: descriptor => descriptor.uiHint === "assignment-assignee",
        component: ({ value }) => <output>{String(value ?? "")}</output>
      },
      {
        id: "assignment.group",
        propertyGroup,
        supports: descriptor => descriptor.uiHint === "assignment-group",
        component: ({ value }) => <output>{String(value ?? "")}</output>
      }
    ];
    const container = renderPanel([
      input("AssigneeId", { referenceKey: "assigneeId", uiHint: "assignment-assignee", isWrapped: true }),
      input("GroupId", { referenceKey: "groupId", uiHint: "assignment-group", isWrapped: true }),
      input("Other", { isWrapped: false })
    ], {
      editors,
      readOnly: true,
      activity: activity({
        assigneeId: { typeName: "System.String", expression: { type: "Literal", value: "alice" } },
        groupId: { typeName: "System.String", expression: { type: "JavaScript", value: "currentGroup()" } }
      })
    });

    const group = container.querySelector<HTMLFieldSetElement>("fieldset.wf-property-editor-group");
    expect(group?.querySelector("legend")?.textContent).toBe("Assignment");
    const descriptionId = group?.getAttribute("aria-describedby");
    expect(descriptionId).toBeTruthy();
    expect(document.getElementById(descriptionId!)?.textContent).toBe("Choose one person or one group.");
    const rows = [...group!.querySelectorAll<HTMLElement>(".wf-property-row")];
    expect(rows).toHaveLength(2);
    expect(rows[0]?.getAttribute("aria-label")).toBe("AssigneeId property");
    expect(rows[1]?.getAttribute("aria-label")).toBe("GroupId property");
    expect(rows[1]?.querySelector(".wf-syntax-picker-trigger")?.getAttribute("aria-label")).toContain("GroupId expression syntax");
    expect(container.querySelector<HTMLElement>('[aria-label="Other property"]')?.closest("fieldset")).toBeNull();
  });

  it("renders a complete editor group once and commits its related literal inputs atomically", () => {
    const onChange = vi.fn();
    const propertyGroup = {
      id: "assignment",
      label: "Assignment",
      description: "Choose one person or one group.",
      inputKeys: ["AssigneeId", "GroupId"],
      component: ({ inputs, context }: import("@elsa-workflows/studio-sdk").StudioActivityPropertyEditorGroupProps) => <>
        <output aria-label="Assignment input count">{inputs.length}</output>
        <button type="button" aria-label="Assign a person" onClick={() => context.setLiteralInputs?.({ AssigneeId: "alice", GroupId: null })}>Assign</button>
      </>
    };
    const editors: StudioActivityPropertyEditorContribution[] = [
      { id: "assignment.person", propertyGroup, supports: descriptor => descriptor.uiHint === "assignment-person", component: () => null },
      { id: "assignment.group", propertyGroup, supports: descriptor => descriptor.uiHint === "assignment-group", component: () => null }
    ];
    const container = renderPanel([
      input("AssigneeId", { referenceKey: "AssigneeId", uiHint: "assignment-person", isWrapped: true }),
      input("GroupId", { referenceKey: "GroupId", uiHint: "assignment-group", isWrapped: true }),
      input("Other", { isWrapped: false })
    ], {
      activity: activity({
        AssigneeId: { typeName: "System.String", expression: { type: "Literal", value: "" } },
        GroupId: { typeName: "System.String", expression: { type: "Literal", value: "reviewers" } },
        Other: "preserve"
      }),
      editors,
      onChange
    });

    expect(container.querySelector('[aria-label="Assignment input count"]')?.textContent).toBe("2");
    expect(container.querySelectorAll(".wf-property-row")).toHaveLength(1);
    flushSync(() => container.querySelector<HTMLButtonElement>('[aria-label="Assign a person"]')!.click());

    expect(onChange).toHaveBeenCalledTimes(1);
    expect(onChange.mock.calls[0][0].AssigneeId.expression.value).toBe("alice");
    expect(onChange.mock.calls[0][0].GroupId.expression.value).toBeNull();
    expect(onChange.mock.calls[0][0].Other).toBe("preserve");
  });

  it("clears the sibling in the same commit when a grouped host row switches to an expression", () => {
    const onChange = vi.fn();
    const propertyGroup = {
      id: "assignment",
      label: "Assignment",
      inputKeys: ["AssigneeId", "GroupId"],
      component: ({ renderExpressionEditor }: import("@elsa-workflows/studio-sdk").StudioActivityPropertyEditorGroupProps) => <>
        {renderExpressionEditor("AssigneeId")}
      </>
    };
    const editors: StudioActivityPropertyEditorContribution[] = [
      { id: "assignment.person", propertyGroup, supports: descriptor => descriptor.uiHint === "assignment-person", component: () => null },
      { id: "assignment.group", propertyGroup, supports: descriptor => descriptor.uiHint === "assignment-group", component: () => null }
    ];
    const container = renderPanel([
      input("AssigneeId", { referenceKey: "AssigneeId", uiHint: "assignment-person", isWrapped: true }),
      input("GroupId", { referenceKey: "GroupId", uiHint: "assignment-group", isWrapped: true })
    ], {
      activity: activity({
        AssigneeId: { typeName: "System.String", expression: { type: "Literal", value: "" } },
        GroupId: { typeName: "System.String", expression: { type: "Literal", value: "reviewers" }, argumentExtras: { marker: "keep" } }
      }),
      editors,
      onChange
    });

    expect(container.querySelector(".wf-property-row")?.outerHTML).toContain("wf-syntax-picker-trigger");
    flushSync(() => container.querySelector<HTMLButtonElement>(".wf-syntax-picker-trigger")!.click());
    const javaScript = [...document.querySelectorAll<HTMLButtonElement>("[role='option']")].find(option => option.textContent === "JavaScript");
    expect(javaScript).toBeDefined();
    flushSync(() => javaScript!.click());

    expect(onChange).toHaveBeenCalledTimes(1);
    expect(onChange.mock.calls[0][0].AssigneeId.expression.type).toBe("JavaScript");
    expect(onChange.mock.calls[0][0].GroupId.expression).toEqual({ type: "Literal", value: null });
    expect(onChange.mock.calls[0][0].GroupId.argumentExtras.marker).toBe("keep");
  });

  it("preserves sibling inputs when a grouped editor opts into independent expressions", () => {
    const onChange = vi.fn();
    const propertyGroup = {
      id: "task-form",
      label: "Task form",
      inputKeys: ["FormId", "FormVersion"],
      preserveSiblingOnExpression: true,
      component: ({ renderExpressionEditor }: import("@elsa-workflows/studio-sdk").StudioActivityPropertyEditorGroupProps) => <>
        {renderExpressionEditor("FormId")}
      </>
    };
    const editors: StudioActivityPropertyEditorContribution[] = [
      { id: "task-form.id", propertyGroup, supports: descriptor => descriptor.uiHint === "task-form-id", component: () => null },
      { id: "task-form.version", propertyGroup, supports: descriptor => descriptor.uiHint === "task-form-version", component: () => null }
    ];
    const container = renderPanel([
      input("FormId", { referenceKey: "FormId", uiHint: "task-form-id", isWrapped: true }),
      input("FormVersion", { referenceKey: "FormVersion", uiHint: "task-form-version", isWrapped: true })
    ], {
      activity: activity({
        FormId: { typeName: "System.String", expression: { type: "Literal", value: "" } },
        FormVersion: { typeName: "System.String", expression: { type: "Literal", value: "1" }, argumentExtras: { marker: "keep" } }
      }),
      editors,
      onChange
    });

    flushSync(() => container.querySelector<HTMLButtonElement>(".wf-syntax-picker-trigger")!.click());
    const javaScript = [...document.querySelectorAll<HTMLButtonElement>("[role='option']")].find(option => option.textContent === "JavaScript");
    expect(javaScript).toBeDefined();
    flushSync(() => javaScript!.click());

    expect(onChange).toHaveBeenCalledTimes(1);
    expect(onChange.mock.calls[0][0].FormId.expression.type).toBe("JavaScript");
    expect(onChange.mock.calls[0][0].FormVersion.expression).toEqual({ type: "Literal", value: "1" });
    expect(onChange.mock.calls[0][0].FormVersion.argumentExtras.marker).toBe("keep");
  });

  it("falls back to individual property rows when the required group inputs are incomplete", () => {
    const propertyGroup = {
      id: "assignment",
      label: "Assignment",
      inputKeys: ["AssigneeId", "GroupId"],
      component: () => <output data-testid="combined-assignment">Combined</output>
    };
    const editors: StudioActivityPropertyEditorContribution[] = [{
      id: "assignment.person",
      propertyGroup,
      supports: descriptor => descriptor.uiHint === "assignment-person",
      component: ({ value }) => <output>{String(value ?? "")}</output>
    }];
    const container = renderPanel([input("AssigneeId", { uiHint: "assignment-person", isWrapped: false })], { editors });

    expect(container.querySelector('[data-testid="combined-assignment"]')).toBeNull();
    expect(container.querySelector(".wf-property-row[aria-label='AssigneeId property']")).not.toBeNull();
  });

  it("binds a selected workflow input into JavaScript args and preserves the expression source", async () => {
    const changes: ActivityNode[] = [];
    const source = "`Started Order ID: ${args.OrderId}`";
    const container = renderPanel([input("Text", { referenceKey: "text", isWrapped: true })], {
      activity: activity({ text: {
        typeName: "System.String",
        expression: {
          type: "JavaScript",
          value: {
            language: "JavaScript",
            source,
            resultType: { alias: "String", collectionKind: "Single" },
            parameters: { Existing: { kind: "Literal", value: "preserve me" } },
            options: {},
            capabilityProfile: "binding-readonly-v1"
          }
        }
      } }),
      workflowState: {
        inputs: [{ referenceKey: "input-order", name: "OrderId", displayName: "Order ID" }]
      },
      onChange: next => changes.push(next)
    });

    expect(container.querySelector(".wf-disclosure-chip")).toBeNull();
    expect(container.querySelector(".wf-js-input-bindings select")).toBeNull();
    chooseFieldAction(container, "Show workflow input bindings");
    await vi.waitFor(() => expect(container.querySelector(".wf-js-input-bindings select")).not.toBeNull());
    const picker = container.querySelector<HTMLSelectElement>(".wf-js-input-bindings select")!;
    expect(picker).not.toBeNull();
    flushSync(() => {
      picker.value = "OrderId";
      picker.dispatchEvent(new Event("change", { bubbles: true }));
    });

    const saved = (changes.at(-1)!.text as { expression: { value: Record<string, unknown> } }).expression.value;
    expect(saved).toMatchObject({
      language: "JavaScript",
      source,
      resultType: { alias: "String", collectionKind: "Single" },
      parameters: {
        Existing: { kind: "Literal", value: "preserve me" },
        OrderId: { kind: "WorkflowRequest", memberKey: "OrderId" }
      }
    });
    expect(container.textContent).toContain("args.OrderId");

    const remove = container.querySelector<HTMLButtonElement>("button[aria-label='Remove OrderId binding']")!;
    flushSync(() => remove.click());
    const removed = (changes.at(-1)!.text as { expression: { value: { source: string; parameters: Record<string, unknown> } } }).expression.value;
    expect(removed).toMatchObject({
      source,
      parameters: { Existing: { kind: "Literal", value: "preserve me" } }
    });
    expect(Object.keys(removed.parameters)).toEqual(["Existing"]);
  });

  it("keeps workflow input bindings collapsed and intact when reopened", async () => {
    const source = "args.OrderId";
    const binding = { kind: "WorkflowRequest", memberKey: "OrderId" };
    const container = renderPanel([input("Text", { referenceKey: "text", isWrapped: true })], {
      activity: activity({ text: {
        typeName: "System.String",
        expression: {
          type: "JavaScript",
          value: {
            language: "JavaScript",
            source,
            resultType: { alias: "String", collectionKind: "Single" },
            parameters: { OrderId: binding },
            options: {},
            capabilityProfile: "binding-readonly-v1"
          }
        }
      } }),
      workflowState: { inputs: [{ referenceKey: "input-order", name: "OrderId", displayName: "Order ID" }] }
    });

    expect(container.querySelector(".wf-disclosure-chip")?.textContent).toBe("1 workflow input binding");
    expect(container.querySelector(".wf-js-input-bindings select")).toBeNull();
    expect(container.querySelector("[aria-label='Bound workflow inputs']")).toBeNull();

    chooseFieldAction(container, "Show workflow input bindings");
    expect(container.textContent).toContain("OrderId");
    chooseFieldAction(container, "Hide workflow input bindings");
    expect(container.querySelector(".wf-js-input-bindings select")).toBeNull();

    flushSync(() => container.querySelector<HTMLButtonElement>(".wf-disclosure-chip")!.click());
    expect(document.activeElement).toBe(fieldMenuTrigger(container));
    expect(container.textContent).toContain("OrderId → args.OrderId");
  });

  it("lets read-only authors inspect bindings while keeping mutation controls disabled", async () => {
    const binding = { kind: "WorkflowRequest", memberKey: "OrderId" };
    const changes: ActivityNode[] = [];
    const container = renderPanel([input("Text", { referenceKey: "text", isWrapped: true })], {
      activity: activity({ text: {
        typeName: "System.String",
        expression: {
          type: "JavaScript",
          value: {
            language: "JavaScript",
            source: "args.OrderId",
            resultType: { alias: "String", collectionKind: "Single" },
            parameters: { OrderId: binding },
            options: {},
            capabilityProfile: "binding-readonly-v1"
          }
        }
      } }),
      workflowState: { inputs: [{ referenceKey: "input-order", name: "OrderId", displayName: "Order ID" }] },
      readOnly: true,
      onChange: next => changes.push(next)
    });

    chooseFieldAction(container, "Show workflow input bindings");
    expect(container.querySelector<HTMLSelectElement>(".wf-js-input-bindings select")?.disabled).toBe(true);
    expect(container.querySelector<HTMLButtonElement>("button[aria-label='Remove OrderId binding']")?.disabled).toBe(true);
    expect(container.textContent).toContain("OrderId → args.OrderId");
    expect(changes).toHaveLength(0);
  });

  it("keeps a stale workflow input binding removable after the input is deleted", async () => {
    const changes: ActivityNode[] = [];
    const container = renderPanel([input("Text", { referenceKey: "text", isWrapped: true })], {
      activity: activity({ text: {
        typeName: "System.String",
        expression: {
          type: "JavaScript",
          value: {
            language: "JavaScript",
            source: "args.OrderId",
            resultType: { alias: "String", collectionKind: "Single" },
            parameters: { OrderId: { kind: "WorkflowRequest", memberKey: "OrderId" } },
            options: {},
            capabilityProfile: "binding-readonly-v1"
          }
        }
      } }),
      workflowState: { inputs: [] },
      onChange: next => changes.push(next)
    });

    chooseFieldAction(container, "Show workflow input bindings");
    await vi.waitFor(() => expect(container.querySelector(".wf-js-input-bindings select")).not.toBeNull());
    const picker = container.querySelector<HTMLSelectElement>(".wf-js-input-bindings select")!;
    expect(picker.disabled).toBe(true);
    expect(container.textContent).toContain("OrderId (missing workflow input)");

    const remove = container.querySelector<HTMLButtonElement>("button[aria-label='Remove OrderId binding']")!;
    flushSync(() => remove.click());
    expect((changes.at(-1)!.text as { expression: { value: { parameters: unknown } } }).expression.value.parameters).toEqual({});
    expect(container.querySelector(".wf-js-input-bindings select")).toBeNull();
  });

  it("lets authors remove a malformed workflow input binding with no member key", async () => {
    const changes: ActivityNode[] = [];
    const container = renderPanel([input("Text", { referenceKey: "text", isWrapped: true })], {
      activity: activity({ text: {
        typeName: "System.String",
        expression: {
          type: "JavaScript",
          value: {
            language: "JavaScript",
            source: "args.OrderId",
            resultType: { alias: "String", collectionKind: "Single" },
            parameters: { OrderId: { kind: "WorkflowRequest" } },
            options: {},
            capabilityProfile: "binding-readonly-v1"
          }
        }
      } }),
      workflowState: { inputs: [] },
      onChange: next => changes.push(next)
    });

    chooseFieldAction(container, "Show workflow input bindings");
    await vi.waitFor(() => expect(container.querySelector(".wf-js-input-bindings select")).not.toBeNull());
    expect(container.textContent).toContain("Unknown workflow input (invalid workflow input binding)");
    const remove = container.querySelector<HTMLButtonElement>("button[aria-label='Remove OrderId binding']")!;
    flushSync(() => remove.click());
    expect((changes.at(-1)!.text as { expression: { value: { parameters: unknown } } }).expression.value.parameters).toEqual({});
  });

  it("does not offer input bindings for malformed object-valued expressions", () => {
    const container = renderPanel([input("Text", { referenceKey: "text", isWrapped: true })], {
      activity: activity({ text: {
        typeName: "System.String",
        expression: { type: "JavaScript", value: { language: "JavaScript", source: "args.OrderId", parameters: {} } }
      } }),
      workflowState: { inputs: [{ referenceKey: "input-order", name: "OrderId", displayName: "Order ID" }] }
    });

    expect(container.querySelector(".wf-js-input-bindings")).toBeNull();
  });

  it("allows prototype-key workflow input names to be bound in the picker", async () => {
    const changes: ActivityNode[] = [];
    const container = renderPanel([input("Text", { referenceKey: "text", isWrapped: true })], {
      activity: activity({ text: { typeName: "System.String", expression: { type: "JavaScript", value: "args.constructor" } } }),
      workflowState: { inputs: [{ referenceKey: "input-constructor", name: "constructor", displayName: "constructor" }] },
      onChange: next => changes.push(next)
    });

    chooseFieldAction(container, "Show workflow input bindings");
    await vi.waitFor(() => expect(container.querySelector(".wf-js-input-bindings select")).not.toBeNull());
    const picker = container.querySelector<HTMLSelectElement>(".wf-js-input-bindings select")!;
    expect(picker.querySelector<HTMLOptionElement>("option[value='constructor']")?.disabled).toBe(false);
    flushSync(() => {
      picker.value = "constructor";
      picker.dispatchEvent(new Event("change", { bubbles: true }));
    });

    const parameters = (changes.at(-1)!.text as { expression: { value: { parameters: Record<string, unknown> } } }).expression.value.parameters;
    expect(Object.prototype.hasOwnProperty.call(parameters, "constructor")).toBe(true);
    expect(parameters.constructor).toEqual({ kind: "WorkflowRequest", memberKey: "constructor" });
  });

  it("locks an already expanded editor without disabling Close or accepting stale edits", () => {
    const changes: ActivityNode[] = [];
    let lateEdit: ((value: unknown) => void) | undefined;
    const container = renderPanel([input("Condition", { isWrapped: true })], {
      activity: activity({ condition: { typeName: "System.String", expression: { type: "JavaScript", value: "original" } } }),
      expressionEditors: [{
        id: "locking-editor",
        supports: () => true,
        surfaces: { expanded: props => {
          lateEdit ??= props.onChange;
          return <textarea value={String(props.value)} disabled={props.disabled} onChange={event => props.onChange(event.currentTarget.value)} />;
        } }
      }],
      onChange: next => changes.push(next)
    });
    clickButton(container, "Open expanded Condition editor");
    const dialog = document.querySelector<HTMLElement>(".wf-property-editor-dialog")!;
    const editor = dialog.querySelector<HTMLTextAreaElement>("textarea")!;
    expect(editor.disabled).toBe(false);
    flushSync(() => replaceReadOnly(true));
    expect(editor.disabled).toBe(true);
    const pickers = [...dialog.querySelectorAll<HTMLButtonElement>(".wf-syntax-picker-trigger")];
    expect(pickers).toHaveLength(2);
    expect(pickers.every(button => button.disabled)).toBe(true);
    expect(dialog.querySelector<HTMLButtonElement>("button[aria-label='Close Condition editor']")!.disabled).toBe(false);
    expect(lateEdit).toBeDefined();
    flushSync(() => lateEdit!("late edit"));
    expect(changes).toHaveLength(0);
    flushSync(() => replaceReadOnly(false));
    expect(editor.disabled).toBe(false);
    expect(editor.value).toBe("original");
  });

  it("does not invent expression types when the backend returns none", () => {
    const container = renderPanel([
      input("Message", { isWrapped: true, defaultSyntax: "Literal" })
    ], {
      expressionDescriptors: [],
      activity: activity({
        message: { typeName: "System.String", expression: { type: "Literal", value: "hello" } }
      })
    });

    expect(container.textContent).toContain("No expression types are available.");
    expect(container.textContent).toContain("No editor is available for Literal");
    expect(container.textContent).not.toContain("JavaScript");
    expect(container.textContent).not.toContain("Liquid");
  });

  it("keeps the syntax picker beside the message of a missing editor (#4742)", () => {
    const container = renderPanel([
      input("Text", { isWrapped: true, defaultSyntax: "Literal" })
    ], {
      // Minimal composition: the backend has no JavaScript descriptor and no editor module is registered.
      expressionDescriptors: backendExpressionDescriptors.filter(descriptor => descriptor.type === "Literal"),
      activity: activity({
        text: { typeName: "System.String", expression: { type: "JavaScript", value: { language: "JavaScript", source: "args.manual" } } }
      })
    });

    const hint = container.querySelector<HTMLElement>(".wf-expression-editor-hint")!;
    expect(hint.textContent).toContain("No editor is available for JavaScript.");
    expect(hint.closest(".wf-expression-field")!.querySelector(".wf-syntax-picker-trigger")).not.toBeNull();
  });

  it("reports loading and failed expression metadata without replacing a preserved backend snapshot", () => {
    const retry = vi.fn();
    const loading = renderPanel([input("Message", { isWrapped: true })], {
      expressionDescriptorStatus: "loading",
      expressionDescriptors: []
    });
    expect(loading.textContent).toContain("Loading expression types...");

    unmountActivePanel();

    const failed = renderPanel([input("Message", { isWrapped: true })], {
      expressionDescriptorStatus: "failed",
      expressionDescriptors: [{ type: "Literal", displayName: "Literal", editingMode: "literal" }],
      onRetryDescriptors: retry
    });
    expect(failed.textContent).toContain("Expression types could not be refreshed. Using the last loaded metadata.");
    flushSync(() => failed.querySelector<HTMLButtonElement>("button.wf-expression-descriptors-retry")!.click());
    expect(retry).toHaveBeenCalledOnce();
  });

  it("orders properties by input order, keeping delivery order for ties (never alphabetical)", () => {
    const container = renderPanel([
      input("Last", { order: 20 }),
      input("Beta", { order: 10 }),
      input("Alpha", { order: 10 })
    ]);

    // Ties keep catalog delivery order (Beta before Alpha), not an alphabetical re-sort (issue #452).
    expect(propertyLabels(container)).toEqual(["Beta", "Alpha", "Last"]);
  });

  it("preserves catalog delivery order when the backend supplies no explicit order (issue #452)", () => {
    const container = renderPanel([
      input("Url"),
      input("Content"),
      input("Method")
    ]);

    // The primary field (Url) is delivered first and must stay first — alphabetical sorting pushed it last.
    expect(propertyLabels(container)).toEqual(["Url", "Content", "Method"]);
  });

  it("uses descriptor metadata to order and label category groups", () => {
    const container = renderPanel([
      input("RetryPolicy", { category: "Advanced" }),
      input("Path", { category: "Simple" })
    ], {
      customProperties: {
        propertyGroups: [
          { category: " ", name: "Advanced", label: " ", displayName: "Advanced settings", order: 20 },
          { category: "Simple", label: "Essentials", order: 10 }
        ]
      }
    });

    expect([...container.querySelectorAll(".wf-property-group h4")].map(heading => heading.textContent))
      .toEqual(["Essentials", "Advanced settings"]);
    expect(propertyLabels(container)).toEqual(["Path", "RetryPolicy"]);
  });

  it("orders unconfigured groups by their first property order", () => {
    const container = renderPanel([
      input("RequestSizeLimit", { category: "Advanced", order: 110 }),
      input("Path", { category: "Simple", order: 10 }),
      input("Policy", { category: "Advanced", order: 100 })
    ]);

    expect([...container.querySelectorAll(".wf-property-group h4")].map(heading => heading.textContent))
      .toEqual(["Simple", "Advanced"]);
    expect(propertyLabels(container)).toEqual(["Path", "Policy", "RequestSizeLimit"]);
  });

  it("keeps unconfigured and uncategorized properties visible in deterministic fallback groups", () => {
    const container = renderPanel([
      input("ZebraValue", { category: "Zebra", order: 200 }),
      input("GeneralValue", { category: null, order: 10 }),
      input("AdvancedValue", { category: "Advanced" })
    ], {
      customProperties: {
        propertyGroups: [{ category: "Advanced", label: "Advanced settings", order: 100 }]
      }
    });

    expect([...container.querySelectorAll(".wf-property-group h4")].map(heading => heading.textContent))
      .toEqual(["General", "Advanced settings", "Zebra"]);
    expect(propertyLabels(container)).toEqual(["GeneralValue", "AdvancedValue", "ZebraValue"]);
  });

  it("shows primary HTTP request inputs directly and keeps one More options section mounted", () => {
    const onChange = vi.fn();
    const container = renderPanel([
      input("Url", { tier: "essential", isRequired: true }),
      input("Method", { tier: "essential", defaultValue: "GET" }),
      input("Content", { tier: "essential" }),
      input("Connection", { tier: "essential", isRequired: false }),
      input("ContentType", { tier: "optional", defaultValue: "text/plain" }),
      input("RequestHeaders", { tier: "optional" }),
      input("ExpectedStatusCodes", { tier: "optional" }),
      input("Timeout", { tier: "optional" })
    ], { onChange });

    const advanced = container.querySelector<HTMLElement>(".studio-advanced-section");
    expect(advanced).not.toBeNull();
    expect(advanced!.querySelector(".studio-disclosure-fold-label")?.textContent).toBe("More options");
    expect(advanced!.querySelector(".studio-disclosure-fold-trigger")?.getAttribute("aria-expanded")).toBe("false");
    expect([...container.querySelectorAll(".wf-properties > .wf-property-group .wf-property-row[role='group']")]
      .map(label => label.getAttribute("aria-label")?.replace(/ property$/, ""))).toEqual(["Url", "Method", "Content", "Connection"]);
    expect([...advanced!.querySelectorAll(".wf-property-row[role='group']")]
      .map(label => label.getAttribute("aria-label")?.replace(/ property$/, ""))).toEqual(["ContentType", "RequestHeaders", "ExpectedStatusCodes", "Timeout"]);
    expect(advanced!.querySelectorAll(".wf-property-row")).toHaveLength(4);
    expect(onChange).not.toHaveBeenCalled();
  });

  it("keeps legacy, unknown, setting, case-mismatched, and required optional inputs directly visible", () => {
    const container = renderPanel([
      input("Legacy"),
      input("NullTier", { tier: null }),
      input("UnknownTier", { tier: "experimental" }),
      input("SettingTier", { tier: "setting" }),
      input("CaseMismatch", { tier: "Optional" }),
      input("RequiredOptional", { tier: "optional", isRequired: true }),
      input("Optional", { tier: "optional", isRequired: false })
    ]);

    const advanced = container.querySelector<HTMLElement>(".studio-advanced-section")!;
    expect([...container.querySelectorAll(".wf-properties > .wf-property-group .wf-property-row[role='group']")]
      .map(label => label.getAttribute("aria-label")?.replace(/ property$/, ""))).toEqual([
      "Legacy", "NullTier", "UnknownTier", "SettingTier", "CaseMismatch", "RequiredOptional"
    ]);
    expect([...advanced.querySelectorAll(".wf-property-row[role='group']")].map(label => label.getAttribute("aria-label")?.replace(/ property$/, "")))
      .toEqual(["Optional"]);
  });

  it("keeps optional fields visible without an error badge when an editor cannot report private errors", async () => {
    const unknownEditor: StudioActivityPropertyEditorContribution = {
      id: "test.unreported-editor",
      supports: descriptor => descriptor.name === "UnknownEditor",
      component: ({ descriptor, value, onChange }) => (
        <input aria-label={descriptor.displayName ?? descriptor.name} value={String(value ?? "")} onChange={event => onChange(event.target.value)} />
      )
    };
    const container = renderPanel([input("UnknownEditor", { tier: "optional" })], { editors: [unknownEditor] });

    const disclosure = container.querySelector<HTMLElement>(".studio-advanced-section")!;
    await vi.waitFor(() => expect(disclosure.querySelector(".studio-disclosure-fold-trigger")?.getAttribute("aria-expanded")).toBe("true"));
    expect(disclosure.querySelector(".studio-status-pill")).toBeNull();
  });

  it("keeps the actual mounted option editor visible when dynamic options change editor selection", async () => {
    const capableFallback: StudioActivityPropertyEditorContribution = {
      id: "test.capable-option-fallback",
      supportsValidationReporting: true,
      supports: (descriptor, context) => descriptor.name === "DynamicEditor" &&
        descriptor.uiSpecifications?.options === undefined && context.readOnly !== true,
      component: ({ descriptor }) => <input aria-label={descriptor.name} value="capable fallback" readOnly />
    };
    const unreportedOptionEditor: StudioActivityPropertyEditorContribution = {
      id: "test.unreported-option-editor",
      supports: (descriptor, context) => descriptor.name === "DynamicEditor" &&
        Array.isArray(descriptor.uiSpecifications?.options) && context.readOnly === true,
      component: ({ descriptor }) => <input aria-label={descriptor.name} value="unreported actual editor" readOnly />
    };
    const container = renderPanel([input("DynamicEditor", {
      tier: "optional",
      uiSpecifications: { optionsProvider: { key: "catalog.dynamic-editor", dependsOn: [] } }
    })], { editors: [capableFallback, unreportedOptionEditor] });

    const disclosure = container.querySelector<HTMLElement>(".studio-advanced-section")!;
    await nextFrame();
    expect(disclosure.querySelector<HTMLInputElement>("input[aria-label='DynamicEditor']")?.value).toBe("unreported actual editor");
    expect(disclosure.querySelector(".studio-disclosure-fold-trigger")?.getAttribute("aria-expanded")).toBe("true");
    expect(disclosure.querySelector(".studio-status-pill")).toBeNull();
  });

  it("keeps the row and editor draft mounted when validation-reporting capability changes", async () => {
    const DraftEditor: StudioActivityPropertyEditorContribution["component"] = ({ descriptor }) => {
      const [draft, setDraft] = React.useState("initial draft");
      return <input aria-label={descriptor.name} value={draft} onChange={event => setDraft(event.target.value)} />;
    };
    const reportingEditor: StudioActivityPropertyEditorContribution = {
      id: "test.capability-change",
      supportsValidationReporting: true,
      supports: descriptor => descriptor.name === "OptionalDraft",
      component: DraftEditor
    };
    const container = renderPanel([input("OptionalDraft", { tier: "optional" })], { editors: [reportingEditor] });
    const row = container.querySelector<HTMLElement>(".wf-property-row")!;
    const editorInput = container.querySelector<HTMLInputElement>("input[aria-label='OptionalDraft']")!;
    changeTextInput(editorInput, "unfinished private draft");

    const { supportsValidationReporting: _supportsValidationReporting, ...unreportedEditor } = reportingEditor;
    flushSync(() => replaceEditors([unreportedEditor]));

    await nextFrame();
    const disclosure = container.querySelector<HTMLElement>(".studio-advanced-section")!;
    expect(container.querySelector(".wf-property-row")).toBe(row);
    expect(disclosure.querySelector(".studio-disclosure-fold-trigger")?.getAttribute("aria-expanded")).toBe("true");
    expect(container.querySelector<HTMLInputElement>("input[aria-label='OptionalDraft']")?.value).toBe("unfinished private draft");
    expect(disclosure.querySelector(".studio-status-pill")).toBeNull();
  });

  it("keeps a selected inline expression editor directly visible without assuming diagnostics are complete", async () => {
    const expressionEditor: StudioExpressionEditorContribution = {
      id: "test.unreported-expression-editor",
      supports: context => context.syntax === "Liquid",
      surfaces: { inline: EchoExpressionEditor }
    };
    const container = renderPanel([input("OptionalExpression", {
      isWrapped: true,
      defaultSyntax: "Liquid",
      tier: "optional"
    })], { expressionEditors: [expressionEditor] });

    const disclosure = container.querySelector<HTMLElement>(".studio-advanced-section")!;
    await vi.waitFor(() => expect(disclosure.querySelector(".studio-disclosure-fold-trigger")?.getAttribute("aria-expanded")).toBe("true"));
    expect(disclosure.querySelector(".studio-status-pill")).toBeNull();
  });

  it("distinguishes an authored default from a synthesized default and recognizes opaque top-level and wire keys", () => {
    const authored = {
      typeName: "System.String",
      expression: { type: "Literal", value: "text/plain" },
      conversion: { mode: "force" },
      argumentExtras: { future: { keep: true } }
    };
    const descriptor = input("ContentType", {
      referenceKey: "http-content-type",
      isWrapped: true,
      defaultSyntax: "Literal",
      defaultValue: "text/plain",
      tier: "optional"
    });
    const authoredContainer = renderPanel([descriptor], {
      activity: activity({ "http-content-type": authored })
    });
    const authoredDisclosure = authoredContainer.querySelector<HTMLElement>(".studio-advanced-section")!;
    expect(authoredDisclosure.querySelector(".studio-disclosure-fold-trigger")?.getAttribute("aria-expanded")).toBe("true");
    expect(authoredDisclosure.querySelector(".studio-disclosure-fold-body")?.hasAttribute("hidden")).toBe(false);

    unmountActivePanel();

    const synthesizedContainer = renderPanel([descriptor]);
    const synthesizedDisclosure = synthesizedContainer.querySelector<HTMLElement>(".studio-advanced-section")!;
    expect(synthesizedDisclosure.querySelector(".studio-disclosure-fold-trigger")?.getAttribute("aria-expanded")).toBe("false");

    unmountActivePanel();

    const wireContainer = renderPanel([input("RequestHeaders", {
      referenceKey: "opaque-header-key",
      isWrapped: true,
      tier: "optional"
    })], {
      activity: activity({ inputs: [{
        referenceKey: "opaque-header-key",
        value: { expressionType: "Literal", value: { Accept: "application/json" } },
        conversion: { mode: "force" },
        futureArgumentField: "keep"
      }] })
    });
    const wireDisclosure = wireContainer.querySelector<HTMLElement>(".studio-advanced-section")!;
    expect(wireDisclosure.querySelector(".studio-disclosure-fold-trigger")?.getAttribute("aria-expanded")).toBe("true");
  });

  it("opens optional fields for host errors, but not warnings, and drops a stale activity error", async () => {
    const editor: StudioExpressionEditorContribution = {
      id: "test.disclosure-diagnostics",
      supports: context => context.syntax === "Literal",
      surfaces: {},
      diagnostics: context => (context.activity as ActivityNode).nodeId === "node-1"
        ? [{ severity: "error", message: "Host-owned validation error" }]
        : [{ severity: "warning", message: "Host-owned warning" }]
    };
    const container = renderPanel([input("Timeout", {
      isWrapped: true,
      defaultSyntax: "Literal",
      tier: "optional"
    })], { expressionEditors: [editor] });
    await nextFrame();

    const previousDisclosure = container.querySelector<HTMLElement>(".studio-advanced-section")!;
    expect(container.textContent).toContain("Host-owned validation error");
    expect(previousDisclosure.querySelector(".studio-disclosure-fold-trigger")?.getAttribute("aria-expanded")).toBe("true");

    flushSync(() => replaceActivity(activity({ nodeId: "node-2" })));
    await nextFrame();
    const currentDisclosure = container.querySelector<HTMLElement>(".studio-advanced-section")!;
    expect(currentDisclosure).not.toBe(previousDisclosure);
    expect(previousDisclosure.isConnected).toBe(false);
    expect(currentDisclosure.querySelector(".studio-disclosure-fold-trigger")?.getAttribute("aria-expanded")).toBe("false");
    expect(container.textContent).not.toContain("Host-owned validation error");
    expect(container.textContent).toContain("Host-owned warning");
  });

  it("opens the Error badge for current semantic validation and clears it when source changes", async () => {
    const validate = vi.fn(async (document: StudioExpressionDocument): Promise<StudioExpressionToolingResult<StudioExpressionValidationResult>> => {
      const diagnostics = document.source === "invalid"
        ? [{
          severity: "error" as const,
          message: "Current semantic error",
          documentId: document.id,
          sourceVersion: document.sourceVersion,
          contextVersion: "context-current"
        }]
        : [];
      return {
        state: diagnostics.length ? "ready" : "supported-empty",
        contractVersion: 1,
        expressionType: "JavaScript",
        contextVersion: "context-current",
        data: {
          documentId: document.id,
          sourceVersion: document.sourceVersion,
          contextVersion: "context-current",
          diagnostics
        }
      };
    });
    const expressionTooling = {
      getAuthoringContext: async (): Promise<StudioExpressionToolingResult<StudioExpressionAuthoringContext>> => ({
        state: "ready",
        contractVersion: 1,
        expressionType: "JavaScript",
        contextVersion: "context-current",
        data: { version: "context-current", workflowInputs: [], visibleVariables: [], visibleActivityOutputs: [] }
      }),
      validate
    } as unknown as StudioExpressionToolingClient;
    const workflowState = {} as WorkflowDefinitionState;
    const expressionEditor: StudioExpressionEditorContribution = {
      id: "test.semantic-validation-expression",
      supports: context => context.syntax === "JavaScript",
      surfaces: {
        inline: ({ context, value, onChange }) => (
          <>
            <input
              aria-label="Semantic source"
              value={String(value ?? "")}
              onFocus={context.onFocus}
              onBlur={context.onBlur}
              onChange={event => onChange(event.target.value)}
            />
          <output data-testid="semantic-validation-state">{context.validation?.state ?? "none"}</output>
          <output data-testid="semantic-validation-error">{context.validation?.data?.diagnostics.find(diagnostic => diagnostic.severity === "error")?.message ?? "none"}</output>
          </>
        )
      }
    };
    const container = renderPanel([input("OptionalSemantic", {
      tier: "optional",
      isWrapped: true,
      defaultSyntax: "JavaScript"
    })], {
      activity: activity({ optionalSemantic: {
        typeName: "System.String",
        expression: { type: "JavaScript", value: "invalid" }
      } }),
      expressionTooling,
      workflowState,
      expressionEditors: [expressionEditor]
    });
    const disclosure = container.querySelector<HTMLElement>(".studio-advanced-section")!;
    const source = container.querySelector<HTMLInputElement>("input[aria-label='Semantic source']")!;
    flushSync(() => source.focus());
    await vi.waitFor(() => {
      expect(container.querySelector("[data-testid='semantic-validation-error']")?.textContent).toBe("Current semantic error");
      expect(disclosure.querySelector(".studio-status-pill")?.getAttribute("data-tone")).toBe("danger");
    });
    expect(validate).toHaveBeenCalled();
    expect(validate.mock.calls[0]?.[0].source).toBe("invalid");

    changeTextInput(source, "valid");
    flushSync(() => source.blur());
    await vi.waitFor(() => {
      expect(validate.mock.calls.at(-1)?.[0].source).toBe("valid");
      expect(disclosure.querySelector(".studio-status-pill")?.getAttribute("data-tone")).toBe("info");
    });
  });

  it("keeps a private TimeSpan validation error discoverable and clears it after recovery", async () => {
    const container = renderPanel([input("Timeout", {
      typeName: "System.TimeSpan",
      defaultValue: "00:00:30",
      tier: "optional"
    })], { editors: builtInPropertyEditors });
    const disclosure = container.querySelector<HTMLElement>(".studio-advanced-section")!;
    const trigger = disclosure.querySelector<HTMLButtonElement>(".studio-disclosure-fold-trigger")!;
    expect(trigger.getAttribute("aria-expanded")).toBe("false");

    flushSync(() => trigger.click());
    const timeout = container.querySelector<HTMLInputElement>("input[aria-label='Timeout']")!;
    changeTextInput(timeout, "not a duration");
    await nextFrame();
    expect(timeout.getAttribute("aria-invalid")).toBe("true");

    flushSync(() => trigger.click());
    await nextFrame();
    expect(trigger.getAttribute("aria-expanded")).toBe("true");

    changeTextInput(timeout, "00:01:15");
    await nextFrame();
    expect(timeout.hasAttribute("aria-invalid")).toBe(false);
    expect(disclosure.querySelector(".studio-status-pill")?.getAttribute("data-tone")).toBe("info");
  });

  it("reports an initial private validation error under StrictMode", async () => {
    const initialErrorEditor: StudioActivityPropertyEditorContribution = {
      id: "test.strict-mode-initial-error",
      supportsValidationReporting: true,
      supports: descriptor => descriptor.name === "StrictError",
      component: function InitialErrorEditor({ descriptor, onValidationChange }) {
        React.useEffect(() => {
          onValidationChange?.(true);
        }, [onValidationChange]);
        return <input aria-label={descriptor.name} />;
      }
    };
    const container = renderPanel([input("StrictError", { tier: "optional" })], {
      editors: [initialErrorEditor],
      strictMode: true
    });
    const disclosure = container.querySelector<HTMLElement>(".studio-advanced-section")!;
    await nextFrame();

    expect(disclosure.querySelector(".studio-disclosure-fold-trigger")?.getAttribute("aria-expanded")).toBe("true");
    expect(disclosure.querySelector(".studio-status-pill")?.getAttribute("data-tone")).toBe("danger");
  });

  it("ignores stale private editor callbacks after activity, draft, and editor scope changes", async () => {
    const staleCallbacks: Array<(hasError: boolean) => void> = [];
    const reportingEditor = (id: string): StudioActivityPropertyEditorContribution => ({
      id,
      supportsValidationReporting: true,
      supports: descriptor => descriptor.name === "ReportedOptional",
      component: ({ onValidationChange }) => {
        if (onValidationChange) staleCallbacks.push(onValidationChange);
        return <button type="button" onClick={() => onValidationChange?.(true)}>Report local error</button>;
      }
    });
    const container = renderPanel([input("ReportedOptional", { tier: "optional" })], {
      editors: [reportingEditor("test.reporting-editor.v1")],
      draftId: "draft-1"
    });
    const currentDisclosure = () => container.querySelector<HTMLElement>(".studio-advanced-section")!;
    const reportError = () => {
      if (currentDisclosure().querySelector(".studio-disclosure-fold-trigger")?.getAttribute("aria-expanded") !== "true") {
        flushSync(() => currentDisclosure().querySelector<HTMLButtonElement>(".studio-disclosure-fold-trigger")!.click());
      }
      const button = [...container.querySelectorAll<HTMLButtonElement>("button")]
        .find(candidate => candidate.textContent?.includes("Report local error"))!;
      flushSync(() => button.click());
    };
    const hasError = () => currentDisclosure().querySelector(".studio-status-pill")?.getAttribute("data-tone") === "danger";

    reportError();
    await nextFrame();
    expect(hasError()).toBe(true);
    const beforeActivityChange = staleCallbacks.at(-1)!;

    flushSync(() => replaceActivity(activity({ nodeId: "node-2" })));
    await nextFrame();
    expect(hasError()).toBe(false);
    flushSync(() => beforeActivityChange(true));
    expect(hasError()).toBe(false);

    reportError();
    await nextFrame();
    expect(hasError()).toBe(true);
    const beforeRevisionChange = staleCallbacks.at(-1)!;

    flushSync(() => replaceActivity(activity({ nodeId: "node-2", activityVersionId: "activity-v2" })));
    await nextFrame();
    expect(hasError()).toBe(false);
    flushSync(() => beforeRevisionChange(true));
    expect(hasError()).toBe(false);

    reportError();
    await nextFrame();
    expect(hasError()).toBe(true);
    const beforeDraftChange = staleCallbacks.at(-1)!;

    flushSync(() => replaceDraftId("draft-2"));
    await nextFrame();
    expect(hasError()).toBe(false);
    flushSync(() => beforeDraftChange(true));
    expect(hasError()).toBe(false);

    reportError();
    await nextFrame();
    expect(hasError()).toBe(true);
    const beforeEditorChange = staleCallbacks.at(-1)!;

    flushSync(() => replaceEditors([{
      id: "test.reporting-editor.v2",
      supportsValidationReporting: true,
      supports: descriptor => descriptor.name === "ReportedOptional",
      component: () => <input aria-label="ReportedOptional" />
    }]));
    await nextFrame();
    expect(hasError()).toBe(false);
    flushSync(() => beforeEditorChange(true));
    expect(hasError()).toBe(false);
  });

  it("aggregates numeric collection editor errors by mounted item and releases removed items", async () => {
    const statusCodes = {
      typeName: "System.Int32",
      expression: { type: "Literal", value: [200, 204] }
    };
    const container = renderPanel([input("ExpectedStatusCodes", {
      typeName: "System.Int32",
      collectionKind: "List",
      isWrapped: true,
      tier: "optional"
    })], {
      editors: builtInPropertyEditors,
      activity: activity({ expectedStatusCodes: statusCodes })
    });
    const disclosure = container.querySelector<HTMLElement>(".studio-advanced-section")!;
    const tone = () => disclosure.querySelector(".studio-status-pill")?.getAttribute("data-tone");
    const entries = () => [...container.querySelectorAll<HTMLInputElement>(".wf-collection-editor input[type='text']")];

    changeTextInput(entries()[0]!, "invalid first");
    changeTextInput(entries()[1]!, "invalid second");
    await nextFrame();
    expect(tone()).toBe("danger");

    flushSync(() => container.querySelector<HTMLButtonElement>("button[aria-label='Remove ExpectedStatusCodes item 1']")!.click());
    await nextFrame();
    expect(tone()).toBe("danger");
    expect(entries()).toHaveLength(1);

    changeTextInput(entries()[0]!, "205");
    await nextFrame();
    expect(tone()).toBe("info");
    expect(entries()[0]!.hasAttribute("aria-invalid")).toBe(false);

    flushSync(() => [...container.querySelectorAll("button")].find(button => button.textContent === " Add item")!.click());
    changeTextInput(entries()[0]!, "invalid before reorder");
    await nextFrame();
    expect(tone()).toBe("danger");
    flushSync(() => clickButton(container, "Move ExpectedStatusCodes item 1 down"));
    await nextFrame();
    expect(entries()[1]!.value).toBe("invalid before reorder");
    expect(tone()).toBe("danger");

    flushSync(() => clickButton(container, "Remove ExpectedStatusCodes item 2"));
    await nextFrame();
    expect(entries()).toHaveLength(1);
    expect(tone()).toBe("info");
  });

  it("aggregates dictionary value errors independently and clears a removed dictionary row", async () => {
    const statusCodes = {
      typeName: "System.Int32",
      expression: { type: "Literal", value: { first: 200, second: 204 } }
    };
    const container = renderPanel([input("ExpectedStatusCodeMap", {
      typeName: "System.Int32",
      collectionKind: "Dictionary",
      isWrapped: true,
      tier: "optional"
    })], {
      editors: builtInPropertyEditors,
      activity: activity({ expectedStatusCodeMap: statusCodes })
    });
    const disclosure = container.querySelector<HTMLElement>(".studio-advanced-section")!;
    const tone = () => disclosure.querySelector(".studio-status-pill")?.getAttribute("data-tone");
    const entries = () => [...container.querySelectorAll<HTMLInputElement>(".wf-dictionary-cell.value input[type='text']")];

    changeTextInput(entries()[0]!, "invalid first");
    changeTextInput(entries()[1]!, "invalid second");
    await nextFrame();
    expect(tone()).toBe("danger");

    flushSync(() => container.querySelector<HTMLButtonElement>("button[aria-label='Remove first']")!.click());
    await nextFrame();
    expect(tone()).toBe("danger");
    expect(entries()).toHaveLength(1);

    changeTextInput(entries()[0]!, "205");
    await nextFrame();
    expect(tone()).toBe("info");
    expect(entries()[0]!.hasAttribute("aria-invalid")).toBe(false);
  });

  it("lets a dedicated expression editor replace the generic dictionary table", async () => {
    const dedicated: StudioExpressionEditorContribution = {
      id: "test.decision-inputs",
      order: 40,
      supports: context => context.descriptor.name === "Inputs",
      surfaces: {
        inline: ({ value, onChange }) => (
          <label>
            amount
            <input
              aria-label="amount"
              value={String((value as { amount?: { value?: string } } | null)?.amount?.value ?? "")}
              onChange={event => onChange({ amount: { kind: "number", value: event.target.value } })}
            />
          </label>
        ),
        expanded: ({ onChange }) => <textarea aria-label="Decision inputs JSON" onChange={event => onChange(JSON.parse(event.target.value))} />
      },
      createDefaultValue: () => ({})
    };
    const container = renderPanel([input("Inputs", {
      referenceKey: "Inputs",
      typeName: "Elsa.Decisions.Core.DecisionValue",
      collectionKind: "Dictionary",
      isWrapped: true
    })], {
      editors: builtInPropertyEditors,
      expressionEditors: [dedicated, createObjectExpressionEditorContribution(() => [])],
      activity: activity({
        Inputs: {
          typeName: "Elsa.Decisions.Core.DecisionValue",
          expression: { type: "Object", value: { amount: { kind: "number", value: "950" } } }
        }
      })
    });
    await nextFrame();
    expect(container.querySelector(".wf-dictionary-editor")).toBeNull();
    expect(container.querySelector<HTMLInputElement>('[aria-label="amount"]')?.value).toBe("950");
  });

  it("names the whole dictionary type and counts its entries", () => {
    const container = renderPanel([input("Headers", { typeName: "System.String", collectionKind: "Dictionary", isWrapped: true })], {
      activity: activity({ headers: { typeName: "System.String", expression: { type: "Literal", value: { Accept: "text/plain" } } } })
    });
    expect(container.querySelector(".wf-expression-kind")?.textContent).toBe("1 entry");

    flushSync(() => container.querySelector<HTMLButtonElement>(".wf-dictionary-open-expanded")!.click());
    expect(document.querySelector("[role='dialog'] header p")?.textContent).toBe("Dictionary<String, String>");
  });

  it("keeps a new dictionary's blank-key error visible after opening and closing its expanded editor", async () => {
    const container = renderPanel([input("Headers", {
      typeName: "System.String",
      collectionKind: "Dictionary",
      isWrapped: true,
      tier: "optional"
    })]);
    const disclosure = container.querySelector<HTMLElement>(".studio-advanced-section")!;
    flushSync(() => container.querySelector<HTMLButtonElement>(".wf-dictionary-actions button[data-dictionary-add]")!.click());
    await nextFrame();
    changeTextInput(container.querySelector<HTMLInputElement>(".wf-dictionary-cell.value input")!, "text/plain");
    await nextFrame();
    (document.activeElement as HTMLElement).blur();
    flushSync(() => container.click());
    await nextFrame();

    const trigger = disclosure.querySelector<HTMLButtonElement>(".studio-disclosure-fold-trigger")!;
    expect(container.textContent).toContain("Key cannot be blank.");
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    expect(disclosure.querySelector(".studio-status-pill")?.getAttribute("data-tone")).toBe("danger");

    flushSync(() => container.querySelector<HTMLButtonElement>(".wf-dictionary-open-expanded")!.click());
    await nextFrame();
    expect(document.querySelector("button[aria-label='Close Headers editor']")).not.toBeNull();

    flushSync(() => document.querySelector<HTMLButtonElement>("button[aria-label='Close Headers editor']")!.click());
    await nextFrame();
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    expect(disclosure.querySelector(".studio-status-pill")?.getAttribute("data-tone")).toBe("danger");
    expect(container.querySelector<HTMLInputElement>(".wf-dictionary-cell.key input")?.getAttribute("aria-invalid")).toBe("true");
  });

  it("keeps an inline expression validation error after the expanded editor closes", async () => {
    const ReportingExpression: StudioExpressionEditorContribution["surfaces"]["inline"] = ({
      onValidationChange,
      context,
      onExpand
    }) => {
      React.useEffect(() => {
        onValidationChange?.(true);
        return () => onValidationChange?.(false);
      }, [onValidationChange]);
      return (
        <div>
          <textarea aria-label={`${context.surface} script`} defaultValue="not a number" />
          {onExpand ? <button type="button" aria-label="Expand from editor" onClick={onExpand}>Expand</button> : null}
        </div>
      );
    };
    const reporting: StudioExpressionEditorContribution = {
      id: "test.blocking-expression",
      supports: context => context.syntax === "JavaScript",
      surfaces: { inline: ReportingExpression, expanded: ReportingExpression }
    };
    const container = renderPanel([input("Template", { isWrapped: true, tier: "optional" })], {
      expressionEditors: [reporting],
      activity: activity({
        template: { typeName: "System.String", expression: { type: "JavaScript", value: "not a number" } }
      })
    });
    const disclosure = container.querySelector<HTMLElement>(".studio-advanced-section")!;
    await nextFrame();
    expect(disclosure.querySelector(".studio-status-pill")?.getAttribute("data-tone")).toBe("danger");
    expect(container.querySelector("textarea[aria-label='inline script']")).not.toBeNull();

    flushSync(() => container.querySelector<HTMLButtonElement>("button[aria-label='Expand from editor']")!.click());
    await nextFrame();
    expect(document.querySelector("button[aria-label='Close Template editor']")).not.toBeNull();
    expect(document.querySelector("textarea[aria-label='expanded script']")).not.toBeNull();

    flushSync(() => document.querySelector<HTMLButtonElement>("button[aria-label='Close Template editor']")!.click());
    await nextFrame();
    expect(document.querySelector("button[aria-label='Close Template editor']")).toBeNull();
    expect(container.querySelector("textarea[aria-label='inline script']")).not.toBeNull();
    expect(disclosure.querySelector(".studio-status-pill")?.getAttribute("data-tone")).toBe("danger");
  });

  it("opens a module-owned structured Inputs editor from its line of actions", async () => {
    const ReportingInputsInline: StudioExpressionEditorContribution["surfaces"]["inline"] = ({
      onValidationChange
    }) => {
      React.useEffect(() => {
        onValidationChange?.(true);
        return () => onValidationChange?.(false);
      }, [onValidationChange]);
      return <input aria-label="amount" defaultValue="" />;
    };
    const ReportingInputsExpanded: StudioExpressionEditorContribution["surfaces"]["expanded"] = ({
      onValidationChange
    }) => {
      React.useEffect(() => {
        onValidationChange?.(true);
        return () => onValidationChange?.(false);
      }, [onValidationChange]);
      return <input aria-label="amount expanded" defaultValue="" />;
    };
    const reporting: StudioExpressionEditorContribution = {
      id: "decisions.inputs",
      supports: context => context.descriptor.name === "Inputs" && (context.syntax === "Object" || context.syntax === "Literal"),
      createDefaultValue: () => ({}),
      surfaces: { inline: ReportingInputsInline, expanded: ReportingInputsExpanded }
    };
    const container = renderPanel([input("Inputs", {
      referenceKey: "Inputs",
      typeName: "Elsa.Decisions.Core.DecisionValue",
      collectionKind: "Dictionary",
      isWrapped: true,
      defaultSyntax: "Object",
      uiHint: "decision-inputs"
    })], {
      expressionEditors: [reporting],
      activity: activity({
        Inputs: { typeName: "Elsa.Decisions.Core.DecisionValue", expression: { type: "Object", value: { amount: { kind: "number", value: "" } } } }
      })
    });
    await nextFrame();
    const expand = container.querySelector<HTMLButtonElement>("button[aria-label='Open expanded Inputs editor']");
    expand!.focus();
    flushSync(() => expand!.click());
    await nextFrame();
    const dialog = document.querySelector<HTMLElement>("[role='dialog']");
    expect(dialog).not.toBeNull();
    expect(dialog?.querySelector("[aria-label='amount expanded']")).not.toBeNull();
    expect(container.querySelector("[aria-label='amount']")).not.toBeNull();
    expect(dialog!.contains(document.activeElement)).toBe(true);
    const focusable = dialogFocusable(dialog!);
    focusable[0].focus();
    window.dispatchEvent(new KeyboardEvent("keydown", { key: "Tab", shiftKey: true, bubbles: true, cancelable: true }));
    expect(document.activeElement).toBe(focusable.at(-1));
    flushSync(() => document.querySelector<HTMLButtonElement>("button[aria-label='Close Inputs editor']")!.click());
    await nextFrame();
    expect(document.querySelector("[role='dialog']")).toBeNull();
    expect(container.querySelector("[aria-label='amount']")).not.toBeNull();
    expect(document.activeElement).toBe(expand);
  });

  it("does not rebuild an unrelated JavaScript row when a sibling input that opted into activity context changes", async () => {
    let scriptRenders = 0;
    const ScriptEditor: StudioExpressionEditorContribution["surfaces"]["inline"] = ({ value }) => {
      scriptRenders += 1;
      return <textarea aria-label="script" data-renders={String(scriptRenders)} defaultValue={String(value ?? "")} />;
    };
    const InputsEditor: StudioExpressionEditorContribution["surfaces"]["inline"] = ({ value }) => {
      const record = value && typeof value === "object" ? value as Record<string, { value?: string }> : {};
      return <output aria-label="amount">{record.amount?.value ?? ""}</output>;
    };
    const inputsValue = (amount: string) => ({
      typeName: "Elsa.Decisions.Core.DecisionValue",
      expression: { type: "Object", value: { amount: { kind: "number", value: amount } } }
    });
    const templateValue = { typeName: "System.String", expression: { type: "JavaScript", value: "return 1;" } };
    const current = activity({
      Decision: { typeName: "System.String", expression: { type: "Literal", value: "approval@latest" } },
      Inputs: inputsValue("950"),
      template: templateValue
    });
    renderPanel([
      input("Decision", { referenceKey: "Decision", isWrapped: true, defaultSyntax: "Literal", uiHint: "decision-version" }),
      input("Inputs", {
        referenceKey: "Inputs",
        typeName: "Elsa.Decisions.Core.DecisionValue",
        isWrapped: true,
        defaultSyntax: "Object"
      }),
      input("Template", { isWrapped: true, defaultSyntax: "JavaScript" })
    ], {
      expressionEditors: [
        {
          id: "decisions.inputs",
          readsActivityContext: true,
          supports: context => context.descriptor.name === "Inputs" && (context.syntax === "Object" || context.syntax === "Literal"),
          surfaces: { inline: InputsEditor }
        },
        {
          id: "test.javascript",
          supports: context => context.syntax === "JavaScript",
          surfaces: { inline: ScriptEditor }
        }
      ],
      activity: current
    });
    await nextFrame();
    const scriptRendersAfterMount = scriptRenders;
    flushSync(() => replaceActivity({ ...current, Inputs: inputsValue("951") }));
    await nextFrame();
    expect(scriptRenders).toBe(scriptRendersAfterMount);

    flushSync(() => replaceActivity({
      ...current,
      Decision: { typeName: "System.String", expression: { type: "Literal", value: "scoring@v1" } },
      Inputs: inputsValue("951")
    }));
    await nextFrame();
    expect(scriptRenders).toBe(scriptRendersAfterMount);
  });

  it("keeps that JavaScript row memoized while property editor contributions are registered but not resolved for it", async () => {
    let scriptRenders = 0;
    const ScriptEditor: StudioExpressionEditorContribution["surfaces"]["inline"] = ({ value }) => {
      scriptRenders += 1;
      return <textarea aria-label="script" data-renders={String(scriptRenders)} defaultValue={String(value ?? "")} />;
    };
    const InputsEditor: StudioExpressionEditorContribution["surfaces"]["inline"] = ({ value }) => {
      const record = value && typeof value === "object" ? value as Record<string, { value?: string }> : {};
      return <output aria-label="amount">{record.amount?.value ?? ""}</output>;
    };
    const inputsValue = (amount: string) => ({
      typeName: "Elsa.Decisions.Core.DecisionValue",
      expression: { type: "Object", value: { amount: { kind: "number", value: amount } } }
    });
    const templateValue = { typeName: "System.String", expression: { type: "JavaScript", value: "return 1;" } };
    const current = activity({
      Decision: { typeName: "System.String", expression: { type: "Literal", value: "approval@latest" } },
      Inputs: inputsValue("950"),
      template: templateValue
    });
    renderPanel([
      input("Decision", { referenceKey: "Decision", isWrapped: true, defaultSyntax: "Literal", uiHint: "decision-version" }),
      input("Inputs", {
        referenceKey: "Inputs",
        typeName: "Elsa.Decisions.Core.DecisionValue",
        isWrapped: true,
        defaultSyntax: "Object"
      }),
      input("Template", { isWrapped: true, defaultSyntax: "JavaScript" })
    ], {
      expressionEditors: [
        {
          id: "decisions.inputs",
          readsActivityContext: true,
          supports: context => context.descriptor.name === "Inputs" && (context.syntax === "Object" || context.syntax === "Literal"),
          surfaces: { inline: InputsEditor }
        },
        {
          id: "test.javascript",
          supports: context => context.syntax === "JavaScript",
          surfaces: { inline: ScriptEditor }
        }
      ],
      // Real hosts register the built-in editors, whose text fallback supports every input. Only a contribution that opted
      // into activity context and supports this row may defeat the memo.
      editors: [
        ...builtInPropertyEditors,
        { id: "test.unrelated-property-editor", readsActivityContext: true, supports: descriptor => descriptor.uiHint === "test-unrelated", component: () => null }
      ],
      activity: current
    });
    await nextFrame();
    const scriptRendersAfterMount = scriptRenders;
    flushSync(() => replaceActivity({ ...current, Inputs: inputsValue("951") }));
    await nextFrame();
    expect(scriptRenders).toBe(scriptRendersAfterMount);

    flushSync(() => replaceActivity({
      ...current,
      Decision: { typeName: "System.String", expression: { type: "Literal", value: "scoring@v1" } },
      Inputs: inputsValue("951")
    }));
    await nextFrame();
    expect(scriptRenders).toBe(scriptRendersAfterMount);
  });

  it("does not let a valid simultaneous dictionary editor instance clear its sibling error", async () => {
    const callbacks = new Map<string, (hasError: boolean) => void>();
    const ReportingValueEditor: StudioActivityPropertyEditorContribution["component"] = ({ descriptor, onValidationChange }) => {
      const instanceId = React.useId();
      React.useEffect(() => {
        if (!onValidationChange) return;
        callbacks.set(instanceId, onValidationChange);
        return () => { callbacks.delete(instanceId); };
      }, [instanceId, onValidationChange]);
      return <input aria-label={descriptor.name} data-validation-instance={instanceId} />;
    };
    const reportingEditor: StudioActivityPropertyEditorContribution = {
      id: "test.reporting-dictionary-value",
      supportsValidationReporting: true,
      supports: (descriptor, context) => descriptor.name === "Headers.Value" && context.scope === "element",
      component: ReportingValueEditor
    };
    const container = renderPanel([input("Headers", {
      typeName: "System.String",
      collectionKind: "Dictionary",
      isWrapped: true,
      tier: "optional"
    })], {
      editors: [reportingEditor],
      activity: activity({ headers: {
        typeName: "System.String",
        expression: { type: "Literal", value: { Accept: "application/json" } }
      } })
    });
    const disclosure = container.querySelector<HTMLElement>(".studio-advanced-section")!;
    await nextFrame();
    expect(callbacks.size).toBe(1);

    flushSync(() => container.querySelector<HTMLButtonElement>(".wf-dictionary-open-expanded")!.click());
    await nextFrame();
    expect(callbacks.size).toBe(2);
    expect(document.querySelectorAll(".wf-dictionary-editor input[data-validation-instance]")).toHaveLength(2);

    const [first, second] = [...callbacks.values()];
    first!(true);
    await nextFrame();
    expect(disclosure.querySelector(".studio-status-pill")?.getAttribute("data-tone")).toBe("danger");

    second!(false);
    await nextFrame();
    expect(disclosure.querySelector(".studio-status-pill")?.getAttribute("data-tone")).toBe("danger");
  });

  it.each([
    { syntax: "JavaScript", value: "headers()" },
    { syntax: "Variable", value: "request-headers" }
  ])("preserves $syntax binding, body, defaults, conversions and extras through HTTP methods and disclosure", ({ syntax, value }) => {
    const contentType = {
      typeName: "System.String",
      expression: { type: "Literal", value: "text/plain" },
      conversion: { mode: "profile", profile: { id: "body-conversion", version: "1" } },
      argumentExtras: { unknown: { preserve: true } }
    };
    const headers = {
      typeName: "System.String",
      expression: { type: syntax, value },
      argumentExtras: { source: "foreign-template" }
    };
    const changes: ActivityNode[] = [];
    const initial = activity({
      method: "GET",
      content: { typeName: "System.String", expression: { type: "Literal", value: "request body" } },
      contentType,
      requestHeaders: headers,
      unrelatedExtra: { preserve: true }
    });
    const container = renderPanel([
      input("Method", { isWrapped: false, tier: "essential", defaultValue: "GET" }),
      input("Content", { isWrapped: true, tier: "essential" }),
      input("ContentType", { isWrapped: true, tier: "optional", defaultValue: "text/plain" }),
      input("RequestHeaders", { isWrapped: true, tier: "optional" })
    ], { activity: initial, onChange: next => changes.push(next) });

    const methodRow = [...container.querySelectorAll<HTMLElement>(".wf-property-row")]
      .find(row => row.getAttribute("aria-label") === "Method property")!;
    const methodInput = methodRow.querySelector<HTMLInputElement>("input")!;
    for (const method of ["HEAD", "POST", "GET"]) {
      changeTextInput(methodInput, method);
      expect(changes.at(-1)).toEqual({ ...initial, method });
    }

    expect(changes.at(-1)?.content).toEqual(initial.content);
    expect(changes.at(-1)?.contentType).toEqual(contentType);
    expect(changes.at(-1)?.requestHeaders).toEqual(headers);
    expect(changes.at(-1)?.unrelatedExtra).toEqual({ preserve: true });
    const section = container.querySelector<HTMLElement>(".studio-advanced-section")!;
    const trigger = section.querySelector<HTMLButtonElement>(".studio-disclosure-fold-trigger")!;
    const rows = [...section.querySelectorAll(".wf-property-row")];
    flushSync(() => trigger.click());
    expect(trigger.getAttribute("aria-expanded")).toBe("false");
    expect(section.querySelector(".studio-status-pill")?.textContent).toBe("2 set");
    expect(section.querySelector(".studio-disclosure-fold-body")?.hasAttribute("hidden")).toBe(true);
    flushSync(() => trigger.click());
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    expect([...section.querySelectorAll(".wf-property-row")]).toEqual(rows);
    expect(changes).toHaveLength(3);
    expect(changes.at(-1)).toEqual({ ...initial, method: "GET" });
  });

  it("places the syntax picker inline with the checkbox contribution", () => {
    const checkboxEditor: StudioActivityPropertyEditorContribution = {
      id: "studio.property.checkbox",
      supports: descriptor => descriptor.typeName === "System.Boolean",
      component: ({ value, disabled, onChange }) => (
        <input
          type="checkbox"
          checked={value === true}
          disabled={disabled}
          onChange={event => onChange(event.target.checked)}
        />
      )
    };
    const container = renderPanel([
      input("CanStartWorkflow", { typeName: "System.Boolean", isWrapped: true, defaultSyntax: "Literal" })
    ], {
      editors: [checkboxEditor],
      activity: activity({
        canStartWorkflow: { typeName: "System.Boolean", expression: { type: "Literal", value: false } }
      })
    });

    const expressionField = container.querySelector(".wf-expression-field");
    expect(expressionField?.querySelector("input[type='checkbox']")).not.toBeNull();
    expect(expressionField?.querySelector(".wf-syntax-picker.inline")).not.toBeNull();
  });

  it("uses normal inline chrome for non-literal Boolean expressions", () => {
    const checkboxEditor: StudioActivityPropertyEditorContribution = {
      id: "studio.property.checkbox",
      supports: descriptor => descriptor.typeName === "System.Boolean",
      component: ({ value, disabled, onChange }) => (
        <input
          type="checkbox"
          checked={value === true}
          disabled={disabled}
          onChange={event => onChange(event.target.checked)}
        />
      )
    };
    const javaScriptEditor: StudioExpressionEditorContribution = {
      id: "javascript.inline",
      supports: context => context.syntax === "JavaScript",
      surfaces: { inline: ({ value }) => <textarea aria-label="JavaScript expression" value={String(value ?? "")} readOnly /> }
    };
    const container = renderPanel([
      input("JavaScriptValue", { typeName: "System.Boolean", isWrapped: true }),
      input("VariableValue", { typeName: "System.Boolean", isWrapped: true })
    ], {
      editors: [checkboxEditor],
      expressionEditors: [javaScriptEditor],
      activity: activity({
        javaScriptValue: { typeName: "System.Boolean", expression: { type: "JavaScript", value: "input.enabled" } },
        variableValue: { typeName: "System.Boolean", expression: { type: "Variable", value: null } }
      })
    });

    expect(container.querySelector(".wf-expression-field textarea[aria-label='JavaScript expression']")).not.toBeNull();
    const referenceRow = container.querySelector(".wf-syntax-picker-trigger[aria-label^='VariableValue expression syntax']")?.closest(".wf-property-row");
    expect(referenceRow?.textContent).toContain("current value is preserved and read-only");
  });

  it("does not steal focus for pre-existing text expressions and still expands regardless of property type", () => {
    const container = renderPanel([
      input("Condition", { typeName: "System.Boolean", isWrapped: true }),
      input("Template", { isWrapped: true })
    ], {
      expressionDescriptors: [
        { type: "Literal", displayName: "Literal", editingMode: "literal" },
        { type: "Python", displayName: "Python", editingMode: "text" }
      ],
      activity: activity({
        condition: { typeName: "System.Boolean", expression: { type: "Python", value: "value and" } },
        template: { typeName: "System.String", expression: { type: "Python", value: "message" } }
      })
    });

    const inlineEditors = [...container.querySelectorAll<HTMLTextAreaElement>("textarea[aria-label$=' expression']")];
    expect(inlineEditors.map(editor => editor.value)).toEqual(["value and", "message"]);
    expect(inlineEditors).not.toContain(document.activeElement);
    expect(container.querySelector("input[type='checkbox']")).toBeNull();

    flushSync(() => container.querySelector<HTMLButtonElement>("button[aria-label='Open expanded Condition editor']")?.click());
    const expanded = document.querySelector<HTMLTextAreaElement>("textarea[aria-label='Condition expanded value']");
    expect(expanded?.value).toBe("value and");
    expect(document.activeElement).toBe(expanded);
  });

  it("keeps one stable expression document across compact and expanded contributed surfaces", () => {
    const contexts: Array<React.ComponentProps<
      NonNullable<StudioExpressionEditorContribution["surfaces"]["inline"]>
    >["context"]> = [];
    const contribution: StudioExpressionEditorContribution = {
      id: "javascript.rich",
      supports: context => context.syntax === "JavaScript",
      surfaces: {
        inline: props => {
          contexts.push(props.context);
          return <button type="button" aria-label="Expand from editor" onClick={props.onExpand}>Compact editor</button>;
        },
        expanded: props => {
          contexts.push(props.context);
          return <div aria-label="Expanded rich editor">{String(props.value)}</div>;
        }
      }
    };
    const container = renderPanel([input("Template", { isWrapped: true })], {
      draftId: "draft-42",
      expressionEditors: [contribution],
      activity: activity({
        template: { typeName: "System.String", expression: { type: "JavaScript", value: "input.name" } }
      })
    });

    const inlineContext = contexts.at(-1)!;
    expect(inlineContext).toMatchObject({ syntax: "JavaScript", surface: "inline" });
    expect(inlineContext.document).toMatchObject({
      draftId: "draft-42",
      activityId: "node-1",
      propertyKey: "Template",
      expressionType: "JavaScript",
      source: "input.name",
      sourceVersion: 0
    });

    flushSync(() => container.querySelector<HTMLButtonElement>("button[aria-label='Expand from editor']")!.click());

    expect(document.querySelector("[aria-label='Expanded rich editor']")).not.toBeNull();
    expect(container.querySelector("[aria-label='Expand from editor']")).toBeNull();
    expect(container.querySelector(".wf-expression-source")?.textContent).toBe("input.name");
    const expandedContext = contexts.at(-1)!;
    expect(expandedContext.surface).toBe("expanded");
    expect(expandedContext.document?.id).toBe(inlineContext.document?.id);
    expect(expandedContext.document?.source).toBe(inlineContext.document?.source);
  });

  it("edits only the source of a portable expression on inline and expanded surfaces", () => {
    const definition = {
      language: "JavaScript",
      source: "args.response.status",
      resultType: { alias: "String", collectionKind: "Single" },
      parameters: {
        response: {
          kind: "ActivityResult",
          isOptional: true,
          producerNodeId: "customer-lookup",
          projectionKey: "status"
        }
      },
      options: { strict: true },
      capabilityProfile: "binding-readonly-v1",
      metadata: { origin: "seeded-workflow" }
    };
    const changes: ActivityNode[] = [];
    const container = renderPanel([input("Template", { isWrapped: true })], {
      onChange: next => changes.push(next),
      activity: activity({
        template: { typeName: "System.String", expression: { type: "JavaScript", value: definition } }
      })
    });

    const inline = container.querySelector<HTMLTextAreaElement>("textarea[aria-label='Template expression']")!;
    expect(inline.value).toBe(definition.source);
    changeTextArea(inline, "args.response.message");
    expect((changes.at(-1)?.template as { expression: { value: unknown } }).expression.value)
      .toEqual({ ...definition, source: "args.response.message" });

    clickButton(container, "Open expanded Template editor");
    const expanded = document.querySelector<HTMLTextAreaElement>("textarea[aria-label='Template expanded value']")!;
    expect(expanded.value).toBe("args.response.message");
    changeTextArea(expanded, "args.response.code");
    expect((changes.at(-1)?.template as { expression: { value: unknown } }).expression.value)
      .toEqual({ ...definition, source: "args.response.code" });
  });

  // Regression: a checklist input stored as an "Object" expression with JSON text (as saves did before structured
  // Literals stayed typed on the wire) reopened with the picker reading "Object" and the checklist replaced by the
  // raw JSON summary.
  it("reopens a saved checklist input as Literal with its checklist intact, not the Object JSON summary", () => {
    const checklistEditor: StudioActivityPropertyEditorContribution = {
      id: "test.multiselect",
      supports: (_descriptor, editorContext) => editorContext.scope === "collection",
      component: ({ value }) => <div className="test-checklist">{(value as unknown[]).join(",")}</div>
    };
    const container = renderPanel([
      input("SupportedMethods", { typeName: "System.String", collectionKind: "List", isWrapped: true })
    ], {
      editors: [checklistEditor],
      expressionEditors: [createObjectExpressionEditorContribution(() => [checklistEditor])],
      // What a draft saved before typed structured Literals holds: expressionType "Object", value a JSON string.
      activity: activity({
        supportedMethods: { typeName: "", expression: { type: "Object", value: '["GET"]' } }
      })
    });

    expect(container.querySelector<HTMLButtonElement>(".wf-syntax-picker-trigger")?.title).toBe("Literal");
    expect(container.querySelector(".test-checklist")?.textContent).toBe("GET");
    expect(container.textContent).not.toContain("Open the expanded editor to edit JSON.");
  });

  it("focuses the replacement textbox when selecting a text expression mode", () => {
    const container = renderPanel([
      input("Template", { isWrapped: true })
    ], {
      activity: activity({
        template: { typeName: "System.String", expression: { type: "Literal", value: "Hello" } }
      })
    });

    flushSync(() => container.querySelector<HTMLButtonElement>(".wf-syntax-picker-trigger")?.click());
    const liquidOption = [...document.querySelectorAll<HTMLButtonElement>("[role='option']")]
      .find(option => option.textContent === "Liquid");
    flushSync(() => liquidOption?.click());

    const replacement = container.querySelector<HTMLTextAreaElement>("textarea[aria-label='Template expression']");
    expect(replacement?.value).toBe("Hello");
    expect(document.activeElement).toBe(replacement);
  });

  it("focuses the syntax picker when the new reference picker still loads its choices", async () => {
    const container = renderPanel([input("Template", { isWrapped: true })], {
      activity: activity({ template: { typeName: "System.String", expression: { type: "Literal", value: "" } } }),
      expressionEditors: [{
        id: "loading-variables",
        supports: context => context.syntax === "Variable",
        createDefaultValue: () => null,
        surfaces: { inline: () => <select disabled /> }
      }]
    });

    flushSync(() => container.querySelector<HTMLButtonElement>(".wf-syntax-picker-trigger")!.click());
    flushSync(() => [...document.querySelectorAll<HTMLButtonElement>("[role='option']")].find(option => option.textContent === "Variable")!.click());
    (document.activeElement as HTMLElement).blur();
    await nextFrame();

    expect(container.querySelector("select")?.disabled).toBe(true);
    expect(document.activeElement).toBe(container.querySelector(".wf-syntax-picker-trigger"));
  });

  it("keeps portable expression source and parameters when switching between text syntaxes", () => {
    const changes: ActivityNode[] = [];
    const source = "args.OrderId";
    const definition = {
      language: "JavaScript",
      source,
      resultType: { alias: "String", collectionKind: "Single" },
      parameters: { OrderId: { kind: "WorkflowRequest", memberKey: "OrderId" } },
      options: {},
      capabilityProfile: "binding-readonly-v1"
    };
    const container = renderPanel([
      input("Text", { referenceKey: "text", typeName: "System.String", isWrapped: true })
    ], {
      activity: activity({ text: { typeName: "System.String", expression: { type: "JavaScript", value: definition } } }),
      workflowState: { inputs: [{ referenceKey: "input-order", name: "OrderId", displayName: "Order ID" }] },
      onChange: next => changes.push(next)
    });

    openAndSelect(container, "Liquid");

    expect(container.querySelector("[role='alertdialog']")).toBeNull();
    expect(container.querySelector<HTMLTextAreaElement>("textarea[aria-label='Text expression']")?.value).toBe(source);
    expect((changes.at(-1)!.text as { expression: { type: string; value: unknown } }).expression).toEqual({
      type: "Liquid",
      value: { ...definition, language: "Liquid" }
    });
  });

  it("confirms removal of expression bindings when switching a portable expression to Literal", () => {
    const changes: ActivityNode[] = [];
    const source = "args.OrderId";
    const definition = {
      language: "JavaScript",
      source,
      resultType: { alias: "String", collectionKind: "Single" },
      parameters: { OrderId: { kind: "WorkflowRequest", memberKey: "OrderId" } },
      options: {},
      capabilityProfile: "binding-readonly-v1"
    };
    const container = renderPanel([
      input("Text", { referenceKey: "text", typeName: "System.String", isWrapped: true })
    ], {
      activity: activity({ text: { typeName: "System.String", expression: { type: "JavaScript", value: definition } } }),
      onChange: next => changes.push(next)
    });

    openAndSelect(container, "Literal");

    const confirmation = container.querySelector<HTMLElement>("[role='alertdialog']");
    expect(confirmation?.textContent).toContain("keep the source text as a Literal value");
    expect(confirmation?.textContent).toContain("remove 1 expression binding");
    expect(changes).toHaveLength(0);

    const removeBindings = [...confirmation!.querySelectorAll<HTMLButtonElement>("button")]
      .find(button => button.textContent === "Remove 1 binding")!;
    flushSync(() => removeBindings.click());

    expect((changes.at(-1)!.text as { expression: { type: string; value: unknown } }).expression).toEqual({
      type: "Literal",
      value: source
    });
  });

  it("keeps an empty portable source when confirming a switch to Literal", () => {
    const changes: ActivityNode[] = [];
    const definition = {
      language: "JavaScript",
      source: "",
      resultType: { alias: "String", collectionKind: "Single" },
      parameters: { OrderId: { kind: "WorkflowRequest", memberKey: "OrderId" } },
      options: {},
      capabilityProfile: "binding-readonly-v1"
    };
    const container = renderPanel([
      input("Text", { referenceKey: "text", typeName: "System.String", defaultValue: "default text", isWrapped: true })
    ], {
      activity: activity({ text: { typeName: "System.String", expression: { type: "JavaScript", value: definition } } }),
      onChange: next => changes.push(next)
    });

    openAndSelect(container, "Literal");

    const confirmation = container.querySelector<HTMLElement>("[role='alertdialog']")!;
    expect(confirmation.textContent).toContain("keep the source text as a Literal value");
    const removeBindings = [...confirmation.querySelectorAll<HTMLButtonElement>("button")]
      .find(button => button.textContent === "Remove 1 binding")!;
    flushSync(() => removeBindings.click());

    expect((changes.at(-1)!.text as { expression: { type: string; value: unknown } }).expression).toEqual({
      type: "Literal",
      value: ""
    });
  });

  it("uses the literal default when switching a bound non-string expression to Literal", () => {
    const changes: ActivityNode[] = [];
    const definition = {
      language: "JavaScript",
      source: "args.Count",
      resultType: { alias: "Int32", collectionKind: "Single" },
      parameters: { Count: { kind: "WorkflowRequest", memberKey: "Count" } },
      options: {},
      capabilityProfile: "binding-readonly-v1"
    };
    const container = renderPanel([
      input("Count", { referenceKey: "count", typeName: "System.Int32", defaultValue: 42, isWrapped: true })
    ], {
      activity: activity({ count: { typeName: "System.Int32", expression: { type: "JavaScript", value: definition } } }),
      onChange: next => changes.push(next)
    });

    openAndSelect(container, "Literal");

    const confirmation = container.querySelector<HTMLElement>("[role='alertdialog']")!;
    expect(confirmation.textContent).toContain("will replace the current value and remove 1 expression binding");
    const replace = [...confirmation.querySelectorAll<HTMLButtonElement>("button")]
      .find(button => button.textContent === "Replace value and remove 1 binding")!;
    flushSync(() => replace.click());

    expect((changes.at(-1)!.count as { expression: { type: string; value: unknown } }).expression).toEqual({
      type: "Literal",
      value: 42
    });
  });

  it("preserves an ordinary string expression as a Literal without confirmation", () => {
    const changes: ActivityNode[] = [];
    const container = renderPanel([
      input("Text", { referenceKey: "text", typeName: "System.String", isWrapped: true })
    ], {
      activity: activity({ text: { typeName: "System.String", expression: { type: "JavaScript", value: "hello" } } }),
      onChange: next => changes.push(next)
    });

    openAndSelect(container, "Literal");

    expect(container.querySelector("[role='alertdialog']")).toBeNull();
    expect((changes.at(-1)!.text as { expression: { type: string; value: unknown } }).expression).toEqual({
      type: "Literal",
      value: "hello"
    });
  });

  it("preserves a primitive Literal as visible text when switching to a text expression", () => {
    const changes: ActivityNode[] = [];
    const container = renderPanel([
      input("Count", { typeName: "System.Int32", isWrapped: true })
    ], {
      onChange: next => changes.push(next),
      activity: activity({
        count: { typeName: "System.Int32", expression: { type: "Literal", value: 42 } }
      })
    });

    flushSync(() => container.querySelector<HTMLButtonElement>(".wf-syntax-picker-trigger")?.click());
    const javaScriptOption = [...document.querySelectorAll<HTMLButtonElement>("[role='option']")]
      .find(option => option.textContent === "JavaScript");
    flushSync(() => javaScriptOption?.click());

    expect(changes).toHaveLength(1);
    expect(changes[0]?.count).toEqual({
      typeName: "System.Int32",
      expression: { type: "JavaScript", value: "42" }
    });
  });

  it("preserves rapid edits to separate inputs while the parent draft update is pending", () => {
    const changes: ActivityNode[] = [];
    const container = renderPanel([
      input("A", { referenceKey: "a", typeName: "System.Int32" }),
      input("B", { referenceKey: "b", typeName: "System.Int32" })
    ], {
      activity: activity({ a: "", b: "" }),
      onChange: next => changes.push(next),
      updateActivity: false
    });
    const [inputA, inputB] = container.querySelectorAll<HTMLInputElement>(".wf-property-row input");

    changeTextInput(inputA!, "7");
    changeTextInput(inputB!, "5");

    expect(changes).toHaveLength(2);
    expect(changes[1]).toMatchObject({ a: "7", b: "5" });
  });

  it("prompts before replacing an incompatible value and mutates syntax and value atomically", async () => {
    const changes: ActivityNode[] = [];
    const checkboxEditor: StudioActivityPropertyEditorContribution = {
      id: "studio.property.checkbox",
      supports: descriptor => descriptor.typeName === "System.Boolean",
      component: ({ value, disabled, onChange }) => (
        <input type="checkbox" checked={value === true} disabled={disabled} onChange={event => onChange(event.target.checked)} />
      )
    };
    const container = renderPanel([
      input("Condition", { typeName: "System.Boolean", isWrapped: true })
    ], {
      editors: [checkboxEditor],
      onChange: next => changes.push(next),
      activity: activity({
        condition: { typeName: "System.Boolean", expression: { type: "JavaScript", value: "input.enabled" } }
      })
    });

    openAndSelect(container, "Literal");
    expect(changes).toHaveLength(0);
    expect(container.querySelector<HTMLTextAreaElement>("textarea[aria-label='Condition expression']")?.value).toBe("input.enabled");
    const confirmation = container.querySelector<HTMLElement>("[role='alertdialog']")!;
    const cancel = [...confirmation.querySelectorAll<HTMLButtonElement>("button")].find(button => button.textContent === "Cancel")!;
    await nextFrame();
    expect(document.activeElement).toBe(cancel);

    flushSync(() => cancel.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
    await nextFrame();
    expect(changes).toHaveLength(0);
    expect(container.querySelector("[role='alertdialog']")).toBeNull();
    expect(document.activeElement).toBe(container.querySelector(".wf-syntax-picker-trigger"));

    openAndSelect(container, "Literal");
    const replace = [...container.querySelectorAll<HTMLButtonElement>("[role='alertdialog'] button")]
      .find(button => button.textContent === "Replace value")!;
    flushSync(() => replace.click());
    await nextFrame();

    expect(changes).toHaveLength(1);
    expect(changes[0]?.condition).toEqual({
      typeName: "System.Boolean",
      expression: { type: "Literal", value: false }
    });
    expect(document.activeElement).toBe(container.querySelector("input[type='checkbox']"));
  });

  it("uses the admitted inline Contribution's default when an empty value changes to reference mode", async () => {
    const changes: ActivityNode[] = [];
    const factoryOnly: StudioExpressionEditorContribution = {
      id: "factory-only",
      order: 1,
      supports: context => context.syntax === "Secret",
      surfaces: {},
      createDefaultValue: () => ({ name: "wrong-provider" })
    };
    const admitted: StudioExpressionEditorContribution = {
      id: "secret.inline",
      order: 2,
      supports: context => context.syntax === "Secret",
      surfaces: { inline: TestReferenceEditor },
      createDefaultValue: () => ({ name: "new-secret" })
    };
    const container = renderPanel([input("Credential", { isWrapped: true })], {
      expressionDescriptors: [
        { type: "Literal", displayName: "Literal", editingMode: "literal" },
        { type: "Secret", displayName: "Secret", editingMode: "reference" }
      ],
      expressionEditors: [factoryOnly, admitted],
      onChange: next => changes.push(next),
      activity: activity({
        credential: { typeName: "System.String", expression: { type: "Literal", value: "" } }
      })
    });

    openAndSelect(container, "Secret");
    await nextFrame();

    expect(container.querySelector("[role='alertdialog']")).toBeNull();
    expect(changes).toHaveLength(1);
    expect(changes[0]?.credential).toEqual({
      typeName: "System.String",
      expression: { type: "Secret", value: { name: "new-secret" } }
    });
    expect(document.activeElement).toBe(container.querySelector("input[aria-label='Secret reference']"));
  });

  it("disables structured and reference modes without an inline Contribution and default factory", () => {
    const container = renderPanel([input("Source", { isWrapped: true })], {
      expressionDescriptors: [
        { type: "Literal", displayName: "Literal", editingMode: "literal" },
        { type: "Record", displayName: "Record", editingMode: "structured" },
        { type: "Variable", displayName: "Variable", editingMode: "reference" }
      ],
      expressionEditors: [{
        id: "record.inline-without-default",
        supports: context => context.syntax === "Record",
        surfaces: { inline: TestReferenceEditor }
      }]
    });

    flushSync(() => container.querySelector<HTMLButtonElement>(".wf-syntax-picker-trigger")?.click());
    const options = [...document.querySelectorAll<HTMLButtonElement>("[role='option']")];
    const record = options.find(option => option.textContent?.includes("Record"));
    const variable = options.find(option => option.textContent?.includes("Variable"));
    expect(record?.disabled).toBe(true);
    expect(record?.textContent).toContain("default value factory");
    expect(variable?.disabled).toBe(true);
    expect(variable?.textContent).toContain("inline editor Contribution");
  });

  it("keeps the Object collection Contribution selectable from text mode and defaults it after confirmation", () => {
    const changes: ActivityNode[] = [];
    const collectionType = "System.Collections.Generic.ICollection`1[System.String]";
    const container = renderPanel([input("Items", { typeName: collectionType, isWrapped: true })], {
      expressionDescriptors: [
        { type: "Literal", displayName: "Literal", editingMode: "literal" },
        { type: "JavaScript", displayName: "JavaScript", editingMode: "text" },
        { type: "Object", displayName: "Object", editingMode: "structured" }
      ],
      expressionEditors: [createObjectExpressionEditorContribution(() => [])],
      onChange: next => changes.push(next),
      activity: activity({
        items: { typeName: collectionType, expression: { type: "JavaScript", value: "input.items" } }
      })
    });

    openAndSelect(container, "Object");
    expect(container.querySelector("[role='alertdialog']")).not.toBeNull();
    flushSync(() => [...container.querySelectorAll<HTMLButtonElement>("[role='alertdialog'] button")]
      .find(button => button.textContent === "Replace value")?.click());

    expect(changes).toHaveLength(1);
    expect(changes[0]?.items).toEqual({
      typeName: collectionType,
      expression: { type: "Object", value: [] }
    });
    expect(container.querySelector(".wf-collection-editor")).not.toBeNull();
  });

  it("keeps contribution diagnostics visible when text mode uses the generic inline fallback", () => {
    const liquidEditor: StudioExpressionEditorContribution = {
      id: "liquid.expanded",
      supports: context => context.syntax === "Liquid",
      surfaces: { expanded: () => <div>Enhanced Liquid editor</div> },
      diagnostics: (_context, value) => String(value).endsWith("{")
        ? [{ severity: "warning", code: "LIQUID_DRAFT", message: "Expression is incomplete." }]
        : []
    };
    const container = renderPanel([
      input("Template", { isWrapped: true })
    ], {
      expressionEditors: [liquidEditor],
      activity: activity({
        template: { typeName: "System.String", expression: { type: "Liquid", value: "{{ order.{" } }
      })
    });

    expect(container.querySelector<HTMLTextAreaElement>("textarea[aria-label='Template expression']")?.value).toBe("{{ order.{");
    expect(container.querySelector(".wf-expression-editor-diagnostic.warning")?.textContent)
      .toContain("Expression is incomplete.");
    expect(fieldAction(container, "Show conversion")).not.toBeNull();
    expect(container.querySelector(".wf-property-row-type")).toBeNull();
  });

  it("focuses the field on a click on its caption", () => {
    const container = renderPanel([input("Text", { isWrapped: true })]);

    container.querySelector<HTMLElement>(".wf-property-row-caption")!.click();
    expect(document.activeElement).toBe(container.querySelector("input[type='text'], textarea"));
  });

  it("uses text mode instead of a collection repeater for collection-typed expressions", () => {
    const container = renderPanel([
      input("Items", { typeName: "System.Collections.Generic.ICollection`1[System.String]", isWrapped: true })
    ], {
      activity: activity({
        items: { typeName: "System.Collections.Generic.ICollection`1[System.String]", expression: { type: "JavaScript", value: "input.items" } }
      })
    });

    expect(container.querySelector<HTMLTextAreaElement>("textarea[aria-label='Items expression']")?.value).toBe("input.items");
    expect(container.querySelector(".wf-collection-editor")).toBeNull();
    expect(container.querySelector("button[aria-label='Open expanded Items editor']")).not.toBeNull();
  });

  it("requires an owning Contribution for arbitrary structured syntaxes while Object owns collection authoring", () => {
    const changes: ActivityNode[] = [];
    const collectionType = "System.Collections.Generic.ICollection`1[System.String]";
    const container = renderPanel([
      input("RecordItems", { typeName: collectionType, isWrapped: true }),
      input("ObjectItems", { typeName: collectionType, isWrapped: true })
    ], {
      expressionDescriptors: [
        { type: "Literal", displayName: "Literal", editingMode: "literal" },
        { type: "Object", displayName: "Object", editingMode: "structured" },
        { type: "Record", displayName: "Record", editingMode: "structured" }
      ],
      expressionEditors: [createObjectExpressionEditorContribution(() => [])],
      onChange: next => changes.push(next),
      activity: activity({
        recordItems: { typeName: collectionType, expression: { type: "Record", value: ["one"] } },
        objectItems: { typeName: collectionType, expression: { type: "Object", value: ["one"] } }
      })
    });

    expect(container.querySelectorAll(".wf-collection-editor")).toHaveLength(1);
    expect(container.textContent).toContain("No editor is available for Record.");
    expect(container.textContent).toContain("current value is preserved and read-only");
    expect(container.textContent).not.toContain("No editor is available for Object.");
    const recordRow = [...container.querySelectorAll<HTMLElement>(".wf-property-row")]
      .find(row => row.textContent?.includes("RecordItems"))!;
    flushSync(() => recordRow.querySelector<HTMLButtonElement>(".wf-syntax-picker-trigger")?.click());
    const recordOption = [...document.querySelectorAll<HTMLButtonElement>("[role='option']")]
      .find(option => option.textContent?.includes("Record"));
    expect(recordOption?.getAttribute("aria-selected")).toBe("true");
    expect(recordOption?.disabled).toBe(true);
    expect(changes).toHaveLength(0);
  });

  it("shows a compact scalar Object summary and preserves invalid JSON across expanded-editor reopening", async () => {
    const changes: ActivityNode[] = [];
    const container = renderPanel([input("Payload", { typeName: "System.Object", isWrapped: true })], {
      expressionDescriptors: [
        { type: "Literal", displayName: "Literal", editingMode: "literal" },
        { type: "Object", displayName: "Object", editingMode: "structured" }
      ],
      expressionEditors: [createObjectExpressionEditorContribution(() => [])],
      onChange: next => changes.push(next),
      activity: activity({
        payload: { typeName: "System.Object", expression: { type: "Object", value: { first: 1, second: 2 } } }
      })
    });

    expect(container.querySelector(".wf-object-expression-summary")?.textContent).toContain("2 properties");
    flushSync(() => container.querySelector<HTMLButtonElement>("button[aria-label='Open expanded Payload editor']")?.click());

    // The JSON editor loads when it is opened.
    const expanded = await vi.waitFor(() => {
      const editor = document.querySelector<HTMLTextAreaElement>("textarea[aria-label='Payload JSON value']");
      if (!editor) throw new Error("The JSON editor is still loading.");
      return editor;
    });
    expect(expanded.value).toContain('"first": 1');
    expect(document.querySelector("[role='dialog']")).not.toBeNull();

    changeTextArea(expanded, '{"first":');
    expect(document.querySelector(".studio-code-editor-diagnostics")?.textContent).toContain("Invalid JSON");
    expect(changes).toHaveLength(0);
    flushSync(() => document.querySelector<HTMLButtonElement>("button[aria-label='Close Payload editor']")?.click());
    flushSync(() => container.querySelector<HTMLButtonElement>("button[aria-label='Open expanded Payload editor']")?.click());

    expect(document.querySelector<HTMLTextAreaElement>("textarea[aria-label='Payload JSON value']")?.value).toBe('{"first":');
    expect(document.querySelector(".studio-code-editor-diagnostics")?.textContent).toContain("Invalid JSON");
    expect(inputDrafts.getSnapshot()).toHaveLength(1);
  });

  it("keeps an expanded property editor outside a clipping embedder while inheriting its theme tokens", () => {
    const container = renderPanel([input("Payload", { typeName: "System.Object", isWrapped: true })], {
      expressionDescriptors: [
        { type: "Literal", displayName: "Literal", editingMode: "literal" },
        { type: "Object", displayName: "Object", editingMode: "structured" }
      ],
      expressionEditors: [createObjectExpressionEditorContribution(() => [])],
      activity: activity({
        payload: { typeName: "System.Object", expression: { type: "Object", value: { first: 1 } } }
      })
    });
    container.style.overflow = "hidden";
    container.style.setProperty("--wf-text", "rgb(12, 34, 56)");
    container.style.setProperty("--wf-panel", "rgb(210, 220, 230)");
    flushSync(() => container.querySelector<HTMLButtonElement>("button[aria-label='Open expanded Payload editor']")?.click());
    const dialog = document.body.querySelector<HTMLElement>(".wf-property-editor-dialog");
    expect(dialog).not.toBeNull();
    expect(container.contains(dialog)).toBe(false);
    const portalRoot = dialog!.closest(".wf-tokens") as HTMLElement | null;
    expect(portalRoot).not.toBeNull();
    expect(portalRoot).not.toBe(container);
    expect(portalRoot!.style.getPropertyValue("--wf-text")).toBe("rgb(12, 34, 56)");
    expect(portalRoot!.style.getPropertyValue("--wf-panel")).toBe("rgb(210, 220, 230)");
    container.style.setProperty("--wf-text", "rgb(9, 8, 7)");
    container.style.removeProperty("--wf-panel");
    document.documentElement.setAttribute("data-theme-mode", "dark");
    document.documentElement.setAttribute("data-theme-appearance", "dark");
    document.documentElement.setAttribute("data-color-scheme", "classic");
    return vi.waitFor(() => {
      expect(portalRoot!.style.getPropertyValue("--wf-text")).toBe("rgb(9, 8, 7)");
      expect(portalRoot!.style.getPropertyValue("--wf-panel")).toBe("");
    }).finally(() => {
      document.documentElement.removeAttribute("data-theme-mode");
      document.documentElement.removeAttribute("data-theme-appearance");
      document.documentElement.removeAttribute("data-color-scheme");
    });
  });

  it("disconnects the portal theme observer on close and watches appearance attributes", () => {
    const Original = window.MutationObserver;
    const disconnect = vi.fn();
    const filters: Array<readonly string[] | undefined> = [];
    vi.stubGlobal("MutationObserver", class {
      inner: MutationObserver;
      constructor(callback: MutationCallback) {
        this.inner = new Original(callback);
      }
      observe(target: Node, options?: MutationObserverInit) {
        filters.push(options?.attributeFilter);
        this.inner.observe(target, options);
      }
      disconnect() {
        disconnect();
        this.inner.disconnect();
      }
      takeRecords() {
        return this.inner.takeRecords();
      }
    });
    onTestFinished(() => {
      vi.unstubAllGlobals();
    });

    const container = renderPanel([input("Payload", { typeName: "System.Object", isWrapped: true })], {
      expressionDescriptors: [
        { type: "Literal", displayName: "Literal", editingMode: "literal" },
        { type: "Object", displayName: "Object", editingMode: "structured" }
      ],
      expressionEditors: [createObjectExpressionEditorContribution(() => [])],
      activity: activity({
        payload: { typeName: "System.Object", expression: { type: "Object", value: { first: 1 } } }
      })
    });
    const expand = container.querySelector<HTMLButtonElement>("button[aria-label='Open expanded Payload editor']")!;
    expand.focus();
    flushSync(() => expand.click());
    expect(filters.some(filter =>
      ["data-theme-mode", "data-theme-appearance", "data-color-scheme"].every(name => filter?.includes(name))
    )).toBe(true);

    flushSync(() => document.querySelector<HTMLButtonElement>("button[aria-label='Close Payload editor']")!.click());
    expect(document.body.querySelector(".wf-property-editor-dialog")).toBeNull();
    expect(disconnect).toHaveBeenCalled();
    expect(document.activeElement).toBe(expand);
  });
});

const secretDescriptor: StudioExpressionDescriptor = { type: "Secret", displayName: "Secret", editingMode: "reference" };
const secretPicker: StudioExpressionEditorContribution = {
  id: "secret.picker",
  supports: context => context.syntax === "Secret",
  surfaces: { inline: SecretPickerStub },
  createDefaultValue: () => null
};

function clickButton(scope: ParentNode, label: string) {
  const button = scope.querySelector<HTMLButtonElement>(`button[aria-label='${label}']`);
  expect(button, `button "${label}"`).not.toBeNull();
  flushSync(() => button!.click());
}

describe("secret-only inputs", () => {
  const literalEditor: StudioActivityPropertyEditorContribution = {
    id: "studio.property.singleline",
    supports: () => true,
    component: ({ value, onChange }) => <input type="text" aria-label="Literal editor" value={String(value ?? "")} onChange={event => onChange(event.target.value)} />
  };
  const authorization = input("Authorization", { isWrapped: true, isSensitive: true, isCredential: true, defaultSyntax: "Literal" });
  const legacyLiteral = "plain-old-words";

  const renderSecretOnly = (options: Parameters<typeof renderPanel>[1] = {}, overrides: Partial<StudioActivityInputDescriptor> = {}) => renderPanel([{ ...authorization, ...overrides }, input("Url", { isWrapped: true })], {
    editors: [literalEditor],
    expressionEditors: [secretPicker],
    expressionDescriptors: [...backendExpressionDescriptors, secretDescriptor],
    ...options
  });
  const rowOf = (container: HTMLElement, label: string) =>
    [...container.querySelectorAll<HTMLElement>(".wf-property-row")].find(row => row.getAttribute("aria-label") === `${label} property`)!;
  const syntaxOptions = (row: HTMLElement) => {
    flushSync(() => row.querySelector<HTMLButtonElement>(".wf-syntax-picker-trigger")?.click());
    return [...document.querySelectorAll("[role='option']")].map(option => option.textContent);
  };

  it("defaults to the secret picker ahead of the descriptor's default syntax and offers no literal editor", () => {
    const row = rowOf(renderSecretOnly(), "Authorization");

    expect(row.querySelector<HTMLButtonElement>(".wf-syntax-picker-trigger")?.title).toBe("Secret");
    expect(row.querySelector("[aria-label='Secret picker']")).not.toBeNull();
    expect(row.querySelector("[aria-label='Literal editor']")).toBeNull();
    expect(row.querySelector("input[type='text'], textarea")).toBeNull();
  });

  it("offers only the Secret syntax in the picker, while other inputs keep every syntax", () => {
    const container = renderSecretOnly();

    expect(syntaxOptions(rowOf(container, "Authorization"))).toEqual(["Secret"]);
    flushSync(() => document.body.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
    expect(syntaxOptions(rowOf(container, "Url"))).toEqual(expect.arrayContaining(["Literal", "JavaScript", "Secret"]));
    expect(rowOf(container, "Url").querySelector("[aria-label='Literal editor']")).not.toBeNull();
  });

  const layouts: Array<[string, Partial<StudioActivityInputDescriptor>, StudioExpressionDescriptor["editingMode"]]> = [
    ["reference", {}, "reference"],
    ["inline", {}, "literal"],
    ["multiline", { uiHint: "multiline" }, "reference"],
    ["dictionary", { typeName: "System.Collections.Generic.IDictionary`2[System.String,System.String]" }, "literal"]
  ];

  it.each(layouts)("offers only the Secret syntax in the %s layout", (_layout, overrides, secretMode) => {
    const container = renderSecretOnly({ expressionDescriptors: [...backendExpressionDescriptors, { ...secretDescriptor, editingMode: secretMode }] }, overrides);
    const row = rowOf(container, "Authorization");

    expect(row.querySelectorAll(".wf-syntax-picker-trigger")).toHaveLength(1);
    expect(syntaxOptions(row)).toEqual(["Secret"]);
  });

  it("does not display a value stored before the rule as text", () => {
    const container = renderSecretOnly({
      activity: activity({ authorization: { typeName: "System.String", expression: { type: "Literal", value: legacyLiteral } } })
    });
    const row = rowOf(container, "Authorization");

    expect(container.innerHTML).not.toContain(legacyLiteral);
    expect(row.querySelector<HTMLButtonElement>(".wf-syntax-picker-trigger")?.title).toBe("Secret");
    expect(row.querySelector("[aria-label='Literal editor']")).toBeNull();
    expect(row.querySelector("[aria-label='Secret picker']")?.getAttribute("data-value")).toBe("null");
  });

  it("shows the existing unavailable state, never a literal editor, when the Secret descriptor is absent", () => {
    const container = renderSecretOnly({ expressionEditors: [], expressionDescriptors: backendExpressionDescriptors });
    const row = rowOf(container, "Authorization");

    expect(row.textContent).toContain("No editor is available for Secret.");
    expect(row.querySelector("[aria-label='Literal editor']")).toBeNull();
    expect(row.querySelector("input[type='text'], textarea")).toBeNull();
  });

  it("keeps the secret picker, with its own states, when the backend lists no Secret syntax", () => {
    const row = rowOf(renderSecretOnly({ expressionDescriptors: backendExpressionDescriptors }), "Authorization");

    expect(row.querySelector("[aria-label='Secret picker']")).not.toBeNull();
    expect(row.querySelector("[aria-label='Literal editor']")).toBeNull();
  });

  it("shows the existing unavailable state when the Secret descriptor exists but no secret picker is registered", () => {
    const container = renderSecretOnly({ expressionEditors: [] });
    const row = rowOf(container, "Authorization");

    expect(row.textContent).toContain("No editor is available for Secret.");
    expect(row.querySelector("[aria-label='Literal editor']")).toBeNull();
  });

  it.each(["literal", "text"] as const)("never falls back to a literal, text or expanded editor when the Secret descriptor reports %s mode", mode => {
    const container = renderSecretOnly({
      expressionEditors: [],
      expressionDescriptors: [...backendExpressionDescriptors, { ...secretDescriptor, editingMode: mode }]
    });
    const row = rowOf(container, "Authorization");

    expect(row.textContent).toContain("No editor is available for Secret.");
    expect(row.querySelector("[aria-label='Literal editor']")).toBeNull();
    expect(row.querySelector("input[type='text'], textarea")).toBeNull();
    expect(row.querySelector("button[aria-label='Open expanded Authorization editor']")).toBeNull();
  });

  it("shows no literal editor for a secret-only input the backend marks unwrapped", () => {
    const container = renderPanel([input("Authorization", { isCredential: true })], { editors: [literalEditor] });

    expect(container.textContent).toContain("No editor is available for Secret.");
    expect(container.querySelector("[aria-label='Literal editor']")).toBeNull();
  });

  it("offers no conversion or expand control, writes a picked Secret under the Secret syntax and unbinds the input when it is cleared", () => {
    const changes: ActivityNode[] = [];
    const url = { typeName: "System.String", expression: { type: "Literal", value: "https://example.test" } };
    const container = renderSecretOnly({
      onChange: next => changes.push(next),
      activity: activity({
        authorization: { typeName: "System.String", expression: { type: "Literal", value: legacyLiteral }, conversion: { mode: "json" } },
        url
      })
    });
    const row = rowOf(container, "Authorization");

    // An authored conversion would otherwise show its chip, and the menu offers one on every wrapped input.
    expect(row.querySelector(".wf-disclosure-chip, .wf-conversion-control")).toBeNull();
    expect(fieldAction(row, "Show conversion")).toBeNull();
    expect(row.querySelector("button[aria-label='Open expanded Authorization editor']")).toBeNull();
    // A secret picker that asks to expand does not open the expanded editor, which carries its own conversion control.
    clickButton(row, "Expand secret");
    expect(document.querySelector("[role='dialog'], .wf-conversion-control")).toBeNull();
    expect(changes).toEqual([]);

    clickButton(row, "Pick secret");
    expect(changes).toHaveLength(1);
    expect(changes[0]?.authorization).toEqual({ typeName: "System.String", expression: { type: "Secret", value: { name: "tokens" } }, conversion: { mode: "json" } });

    clickButton(row, "Clear secret");
    expect(changes).toHaveLength(2);
    expect(changes[1]).not.toHaveProperty("authorization");
    expect(changes[1]?.url).toEqual(url);
    expect(JSON.stringify(changes[1])).not.toContain(legacyLiteral);
    expect(document.body.innerHTML).not.toContain(legacyLiteral);
  });
});

describe("property editor context", () => {
  it("gives a property editor the node id of the activity being edited", () => {
    const identityEditor: StudioActivityPropertyEditorContribution = {
      id: "test.identity",
      supports: () => true,
      component: ({ context }) => <span data-activity-id={context.activityId ?? ""} />
    };

    const container = renderPanel([input("Message")], { editors: [identityEditor] });

    expect(container.querySelector("[data-activity-id]")?.getAttribute("data-activity-id")).toBe("node-1");
  });
});

describe("masked inputs", () => {
  const storedValue = "stored-value-words";
  const maskedNotice = "This value is masked. It is preserved and read-only here.";
  // The panel knows the masked editor by its id, and that it presents the field.
  const maskedEditor: StudioActivityPropertyEditorContribution = {
    id: "studio.property.password",
    supports: () => true,
    component: () => <StudioField label="ApiToken"><output>Value set</output></StudioField>
  };
  // Shows everything it is given, as any editor but the masked one would.
  const revealingEditor: StudioActivityPropertyEditorContribution = {
    id: "test.revealing",
    supports: () => true,
    component: ({ value }) => <input type="text" aria-label="Revealing editor" value={JSON.stringify(value)} readOnly />
  };
  // The real Object editor: its expanded surface prints the stored JSON.
  const objectEditor = createObjectExpressionEditorContribution(() => [revealingEditor]);
  const sensitive: Partial<StudioActivityInputDescriptor> = { isSensitive: true };
  const token = (type: string, value: unknown) => ({ typeName: "System.String", expression: { type, value } });
  const renderToken = (
    stored: ReturnType<typeof token>,
    overrides: Partial<StudioActivityInputDescriptor>,
    options: Parameters<typeof renderPanel>[1] = {}
  ) => {
    const changes: ActivityNode[] = [];
    const container = renderPanel([input("ApiToken", { isWrapped: true, ...overrides })], {
      editors: [maskedEditor],
      expressionEditors: [secretPicker, objectEditor],
      expressionDescriptors: [...backendExpressionDescriptors, secretDescriptor],
      onChange: next => changes.push(next),
      activity: activity({ apiToken: stored }),
      ...options
    });
    return { container, changes };
  };
  const switchToJavaScript = (overrides: Partial<StudioActivityInputDescriptor>, stored: unknown = storedValue) => {
    const rendered = renderToken(token("Literal", stored), overrides);
    openAndSelect(rendered.container, "JavaScript");
    return rendered;
  };
  const openExpandedEditor = (container: HTMLElement) => clickButton(container, "Open expanded ApiToken editor");
  const expandedEditor = () => document.querySelector<HTMLElement>("[role='dialog']");
  const expandAffordance = (container: HTMLElement) =>
    container.querySelector(".wf-expression-expand-button, .wf-dictionary-open-expanded");
  const rowPicker = (container: HTMLElement) => container.querySelector(".wf-syntax-picker-trigger");
  const inlineSource = (container: HTMLElement) => container.querySelector<HTMLTextAreaElement>("textarea[aria-label='ApiToken expression']")!.value;
  const replaceButton = () => [...document.querySelectorAll<HTMLButtonElement>("[role='alertdialog'] button")]
    .find(button => button.textContent === "Replace value") ?? null;
  const clearTextFields = () => document.querySelectorAll("textarea, input[type='text']");
  // A React-controlled field's value is not in innerHTML, so each field's value is checked as well.
  const isShown = (text: string) => document.body.innerHTML.includes(text)
    || [...document.querySelectorAll<HTMLInputElement | HTMLTextAreaElement>("input, textarea")].some(field => field.value.includes(text));
  const expectNowhere = (text: string) => expect(isShown(text), `"${text}" is shown`).toBe(false);
  const masked: Array<[string, Partial<StudioActivityInputDescriptor>]> = [
    ["a sensitive input", sensitive],
    ["a password-hinted input", { uiHint: "password" }]
  ];
  // Masked inputs whose Object syntax holds the stored value itself: Object JSON is data deserialized into the input.
  const objectShapes = [
    { shape: "scalar", declared: sensitive, objectValue: { token: storedValue }, objectDefault: {}, literalDefault: "" },
    { shape: "POCO-typed", declared: { ...sensitive, typeName: "Contoso.Settings" }, objectValue: { token: storedValue }, objectDefault: {}, literalDefault: "" },
    { shape: "json-hinted", declared: { ...sensitive, uiHint: "json", typeName: "String", collectionKind: "List" }, objectValue: [storedValue], objectDefault: [], literalDefault: [] },
    { shape: "malformed-collection", declared: { ...sensitive, typeName: "String", collectionKind: "List" }, objectValue: { header: storedValue }, objectDefault: [], literalDefault: [] }
  ];

  it("never offers to expand a sensitive multiline input into a clear-text editor", () => {
    const { container } = renderToken(token("Literal", storedValue), { ...sensitive, uiHint: "multiline" });

    expect(container.textContent).toContain("Value set");
    expect(expandAffordance(container)).toBeNull();
  });

  it.each(masked)("does not carry the stored literal of %s into a text syntax, inline or expanded", (_label, overrides) => {
    const { container, changes } = switchToJavaScript(overrides);
    // Discarding a stored value asks first, like any other lossy switch.
    expect(changes).toEqual([]);
    flushSync(() => replaceButton()!.click());

    expect(changes).toHaveLength(1);
    expect(changes[0]?.apiToken).toEqual(token("JavaScript", ""));
    expect(inlineSource(container)).toBe("");
    expectNowhere(storedValue);

    openExpandedEditor(container);
    expect(document.querySelector<HTMLTextAreaElement>("textarea[aria-label='ApiToken expanded value']")!.value).toBe("");
    expectNowhere(storedValue);
  });

  it.each(masked)("switches %s with nothing stored straight to a text syntax", (_label, overrides) => {
    const { container, changes } = switchToJavaScript(overrides, "");

    expect(container.querySelector("[role='alertdialog']")).toBeNull();
    expect(changes[0]?.apiToken).toEqual(token("JavaScript", ""));
  });

  it("still carries an ordinary input's literal into a text syntax", () => {
    const { container, changes } = switchToJavaScript({});

    expect(container.querySelector("[role='alertdialog']")).toBeNull();
    expect(changes[0]?.apiToken).toEqual(token("JavaScript", storedValue));
    expect(inlineSource(container)).toBe(storedValue);
  });

  // Every syntax switch a masked input can make, from the row and from the expanded editor (which opens only over
  // a text syntax), with a registry whose only editor shows everything. The value stored under Literal or Object
  // must be kept, yet shown nowhere, and no clear-text field may be left editing it. An expression source or a
  // Secret Reference name may show; only those syntaxes offer the expanded editor.
  const surfaces = {
    row: { open: (_container: HTMLElement) => {}, scope: (container: HTMLElement): ParentNode => container },
    "expanded editor": { open: openExpandedEditor, scope: (_container: HTMLElement): ParentNode => expandedEditor()! }
  };
  type Step = {
    shape: string;
    declared: Partial<StudioActivityInputDescriptor>;
    surface: keyof typeof surfaces;
    from: string;
    authored: unknown;
    to: string;
    expandableBefore: boolean;
    shownBefore: boolean;
    asksFirst: boolean;
    storedAfter: unknown;
    expandableAfter: boolean;
    clearTextFieldsAfter: number;
  };
  const scalarSteps: Step[] = [
    { shape: "scalar", declared: sensitive, surface: "row", from: "Literal", authored: storedValue, to: "JavaScript", expandableBefore: false, shownBefore: false, asksFirst: true, storedAfter: "", expandableAfter: true, clearTextFieldsAfter: 1 },
    { shape: "scalar", declared: sensitive, surface: "row", from: "JavaScript", authored: storedValue, to: "Literal", expandableBefore: true, shownBefore: true, asksFirst: false, storedAfter: storedValue, expandableAfter: false, clearTextFieldsAfter: 0 },
    { shape: "scalar", declared: sensitive, surface: "row", from: "Literal", authored: storedValue, to: "Liquid", expandableBefore: false, shownBefore: false, asksFirst: true, storedAfter: "", expandableAfter: true, clearTextFieldsAfter: 1 },
    { shape: "scalar", declared: sensitive, surface: "row", from: "Liquid", authored: storedValue, to: "Literal", expandableBefore: true, shownBefore: true, asksFirst: false, storedAfter: storedValue, expandableAfter: false, clearTextFieldsAfter: 0 },
    { shape: "scalar", declared: sensitive, surface: "row", from: "Literal", authored: storedValue, to: "Secret", expandableBefore: false, shownBefore: false, asksFirst: true, storedAfter: null, expandableAfter: false, clearTextFieldsAfter: 0 },
    { shape: "scalar", declared: sensitive, surface: "row", from: "Secret", authored: { name: storedValue }, to: "Literal", expandableBefore: false, shownBefore: true, asksFirst: true, storedAfter: "", expandableAfter: false, clearTextFieldsAfter: 0 },
    { shape: "scalar", declared: sensitive, surface: "expanded editor", from: "JavaScript", authored: storedValue, to: "Literal", expandableBefore: true, shownBefore: true, asksFirst: false, storedAfter: storedValue, expandableAfter: false, clearTextFieldsAfter: 0 },
    { shape: "scalar", declared: sensitive, surface: "expanded editor", from: "Liquid", authored: storedValue, to: "Literal", expandableBefore: true, shownBefore: true, asksFirst: false, storedAfter: storedValue, expandableAfter: false, clearTextFieldsAfter: 0 },
    { shape: "scalar", declared: sensitive, surface: "expanded editor", from: "JavaScript", authored: storedValue, to: "Secret", expandableBefore: true, shownBefore: true, asksFirst: true, storedAfter: null, expandableAfter: false, clearTextFieldsAfter: 0 },
    { shape: "scalar", declared: sensitive, surface: "expanded editor", from: "Liquid", authored: storedValue, to: "Secret", expandableBefore: true, shownBefore: true, asksFirst: true, storedAfter: null, expandableAfter: false, clearTextFieldsAfter: 0 }
  ];
  // A malformed collection's well-formed default reads back as Literal, so it never offers expansion.
  const objectSteps: Step[] = objectShapes.flatMap(({ shape, declared, objectValue, objectDefault, literalDefault }) => [
    { shape, declared, surface: "row", from: "Literal", authored: storedValue, to: "Object", expandableBefore: false, shownBefore: false, asksFirst: true, storedAfter: objectDefault, expandableAfter: false, clearTextFieldsAfter: 0 },
    { shape, declared, surface: "row", from: "Object", authored: objectValue, to: "Literal", expandableBefore: false, shownBefore: false, asksFirst: true, storedAfter: literalDefault, expandableAfter: false, clearTextFieldsAfter: 0 },
    { shape, declared, surface: "row", from: "Object", authored: objectValue, to: "JavaScript", expandableBefore: false, shownBefore: false, asksFirst: true, storedAfter: "", expandableAfter: true, clearTextFieldsAfter: 1 },
    { shape, declared, surface: "row", from: "JavaScript", authored: storedValue, to: "Object", expandableBefore: true, shownBefore: true, asksFirst: true, storedAfter: objectDefault, expandableAfter: false, clearTextFieldsAfter: 0 },
    { shape, declared, surface: "expanded editor", from: "JavaScript", authored: storedValue, to: "Object", expandableBefore: true, shownBefore: true, asksFirst: true, storedAfter: objectDefault, expandableAfter: false, clearTextFieldsAfter: 0 }
  ]);

  it.each([...scalarSteps, ...objectSteps])("$shape: after switching $from to $to from the $surface, the stored value is nowhere in sight and no clear-text field edits it", step => {
    const { container, changes } = renderToken(token(step.from, step.authored), step.declared, { editors: [revealingEditor] });
    expect(expandAffordance(container) !== null).toBe(step.expandableBefore);
    surfaces[step.surface].open(container);
    expect(isShown(storedValue)).toBe(step.shownBefore);

    openAndSelect(surfaces[step.surface].scope(container), step.to);
    expect(replaceButton() !== null).toBe(step.asksFirst);
    flushSync(() => replaceButton()?.click());

    expect(changes.at(-1)?.apiToken).toEqual(token(step.to, step.storedAfter));
    expectNowhere(storedValue);
    expect(expandedEditor()).toBeNull();
    expect(expandAffordance(container) !== null).toBe(step.expandableAfter);
    expect(clearTextFields()).toHaveLength(step.clearTextFieldsAfter);
  });

  it.each([
    { change: "an undo", nodeId: "node-1", shape: "scalar", declared: sensitive, lands: token("Literal", storedValue) },
    { change: "selecting another activity of the same type", nodeId: "node-2", shape: "scalar", declared: sensitive, lands: token("Literal", storedValue) },
    ...objectShapes.map(({ shape, declared, objectValue }) => ({ change: "an undo", nodeId: "node-1", shape, declared, lands: token("Object", objectValue) }))
  ])("closes the expanded editor when $change lands a $shape input on its stored $lands.expression.type value", ({ nodeId, declared, lands }) => {
    const { container } = renderToken(token("JavaScript", "author-code"), declared, { editors: [revealingEditor] });
    openExpandedEditor(container);
    expect(expandedEditor()).not.toBeNull();

    flushSync(() => replaceActivity(activity({ nodeId, apiToken: lands })));

    expectNowhere(storedValue);
    expect(expandedEditor()).toBeNull();
    expect(clearTextFields()).toHaveLength(0);
  });

  it("returns focus to the row when a switch inside the expanded editor closes it", async () => {
    const { container } = renderToken(token("JavaScript", "author-code"), sensitive);
    openExpandedEditor(container);

    openAndSelect(expandedEditor()!, "Literal");
    await nextFrame();

    expect(expandedEditor()).toBeNull();
    expect(document.activeElement).toBe(rowPicker(container));
  });

  it("returns focus to the row when an undo closes the expanded editor, and does not reopen it by itself", async () => {
    const { container } = renderToken(token("JavaScript", "author-code"), sensitive);
    openExpandedEditor(container);

    flushSync(() => replaceActivity(activity({ apiToken: token("Literal", storedValue) })));
    await nextFrame();
    expect(document.activeElement).toBe(rowPicker(container));

    openAndSelect(container, "JavaScript");
    flushSync(() => replaceButton()!.click());
    expect(container.querySelector<HTMLTextAreaElement>("textarea[aria-label='ApiToken expression']")).not.toBeNull();
    expect(expandedEditor()).toBeNull();
  });

  it("moves focus from elsewhere in the row to its syntax picker when the expanded editor closes under it", async () => {
    const { container } = renderToken(token("JavaScript", "author-code"), sensitive);
    openExpandedEditor(container);
    // In the row but outside the expanded editor when the editor closes.
    fieldMenuTrigger(container)!.focus();

    flushSync(() => replaceActivity(activity({ apiToken: token("Literal", storedValue) })));
    await nextFrame();

    expect(expandedEditor()).toBeNull();
    expect(document.activeElement).toBe(rowPicker(container));
  });

  it("leaves focus on another activity selected while the expanded editor is open", async () => {
    const canvasNode = document.body.appendChild(document.createElement("button"));
    onTestFinished(() => canvasNode.remove());
    const { container } = renderToken(token("JavaScript", "author-code"), sensitive);
    openExpandedEditor(container);
    canvasNode.focus();

    flushSync(() => replaceActivity(activity({ nodeId: "node-2", apiToken: token("Literal", storedValue) })));
    await nextFrame();

    expect(expandedEditor()).toBeNull();
    expect(document.activeElement).toBe(canvasNode);
  });

  // The expanded editor's open state follows the row's expandability for every input, masked or not.
  it("closes an ordinary input's expanded editor when a switch inside it leaves the row unexpandable", () => {
    const { container, changes } = renderToken(token("JavaScript", "author-code"), { uiHint: "dropdown" }, { editors: [revealingEditor] });
    openExpandedEditor(container);

    openAndSelect(expandedEditor()!, "Literal");

    expect(changes.at(-1)?.apiToken).toEqual(token("Literal", "author-code"));
    expect(expandedEditor()).toBeNull();
    expect(container.querySelector<HTMLInputElement>("input[aria-label='Revealing editor']")?.value).toBe('"author-code"');
  });

  it.each([
    { label: "a password-hinted number", declared: { uiHint: "password", typeName: "Int32" }, stored: token("Literal", 731904), shown: "731904", editors: [revealingEditor] },
    { label: "a sensitive text input another editor claims ahead of the masked one", declared: sensitive, stored: token("Literal", storedValue), shown: storedValue, editors: [revealingEditor, maskedEditor] },
    { label: "a sensitive list the masked editor claims", declared: { ...sensitive, typeName: "String", collectionKind: "List" }, stored: token("Literal", [storedValue]), shown: storedValue, editors: [maskedEditor, revealingEditor] },
    { label: "a sensitive dictionary the masked editor claims", declared: { ...sensitive, typeName: "String", collectionKind: "Dictionary" }, stored: token("Literal", { header: storedValue }), shown: storedValue, editors: [maskedEditor, revealingEditor] },
    { label: "a sensitive input under a syntax without a descriptor", declared: sensitive, stored: token("CSharp", storedValue), shown: storedValue, editors: [maskedEditor] },
    ...objectShapes.map(({ shape, declared, objectValue }) => ({ label: `a ${shape} input's Object value`, declared, stored: token("Object", objectValue), shown: storedValue, editors: [revealingEditor] }))
  ] as Array<{ label: string; declared: Partial<StudioActivityInputDescriptor>; stored: ReturnType<typeof token>; shown: string; editors: StudioActivityPropertyEditorContribution[] }>)(
    "masks the stored value of $label: the masked notice, no editor, no expanded editor and no write",
    ({ declared, stored, shown, editors }) => {
      const { container, changes } = renderToken(stored, declared, { editors });

      expectNowhere(shown);
      expect(container.textContent).toContain(maskedNotice);
      expect(container.textContent).not.toContain("Value set");
      expect(expandAffordance(container)).toBeNull();
      expect(changes).toEqual([]);
    }
  );

  const switchToJavaScriptAndReplace = (container: HTMLElement) => {
    openAndSelect(container, "JavaScript");
    expect(replaceButton()).not.toBeNull();
    flushSync(() => replaceButton()!.click());
  };

  const literalEditor: StudioExpressionEditorContribution = { id: "test.literal", supports: context => context.syntax === "Literal", surfaces: { inline: EchoExpressionEditor } };
  const withExpressionTypes = [...backendExpressionDescriptors, secretDescriptor];

  it.each([
    ["a Literal editor", literalEditor, withExpressionTypes, () => {}],
    ["a Literal editor while expression types are unavailable", literalEditor, [], () => {}],
    ["Literal diagnostics", { id: "test.diagnostics", supports: context => context.syntax === "Literal", surfaces: {}, diagnostics: (_context, value) => [{ message: String(value) }] }, withExpressionTypes, () => {}],
    ["a JavaScript default built from its document", { id: "test.javascript", supports: context => context.syntax === "JavaScript", surfaces: { inline: EchoExpressionEditor }, createDefaultValue: context => context.document?.source }, withExpressionTypes, switchToJavaScriptAndReplace]
  ] as Array<[string, StudioExpressionEditorContribution, StudioExpressionDescriptor[], (container: HTMLElement) => void]>)("gives nothing of a masked literal to %s", (_label, contribution, expressionDescriptors, act) => {
    const { container } = renderToken(token("Literal", storedValue), sensitive, { expressionEditors: [secretPicker, contribution], expressionDescriptors });

    act(container);

    expectNowhere(storedValue);
  });
});

function SecretPickerStub({ value, onChange, onExpand }: React.ComponentProps<NonNullable<StudioExpressionEditorContribution["surfaces"]["inline"]>>) {
  return (
    <div aria-label="Secret picker" data-value={JSON.stringify(value)}>
      <button type="button" aria-label="Pick secret" onClick={() => onChange({ name: "tokens" })} />
      <button type="button" aria-label="Clear secret" onClick={() => onChange(null)} />
      <button type="button" aria-label="Expand secret" onClick={() => onExpand?.()} />
    </div>
  );
}

function EchoExpressionEditor({ value }: React.ComponentProps<NonNullable<StudioExpressionEditorContribution["surfaces"]["inline"]>>) {
  return <output>{String(value)}</output>;
}

function TestReferenceEditor({ value, disabled, initialFocus }: React.ComponentProps<NonNullable<StudioExpressionEditorContribution["surfaces"]["inline"]>>) {
  const ref = React.useRef<HTMLInputElement>(null);
  React.useEffect(() => {
    if (initialFocus) ref.current?.focus();
  }, [initialFocus]);
  return <input ref={ref} aria-label="Secret reference" value={JSON.stringify(value)} disabled={disabled} readOnly />;
}

function openAndSelect(scope: ParentNode, label: string) {
  const trigger = scope.querySelector<HTMLButtonElement>(".wf-syntax-picker-trigger");
  expect(trigger, "syntax picker").not.toBeNull();
  flushSync(() => trigger!.click());
  const option = [...document.querySelectorAll<HTMLButtonElement>("[role='option']")]
    .find(candidate => candidate.textContent === label);
  expect(option, `${label} option`).toBeDefined();
  flushSync(() => option!.click());
}

async function nextFrame() {
  await new Promise<void>(resolve => requestAnimationFrame(() => resolve()));
}

function dialogFocusable(dialog: HTMLElement) {
  return [...dialog.querySelectorAll<HTMLElement>(
    "button, input:not([type='hidden']), textarea, select, [href], [contenteditable='true'], [tabindex]"
  )].filter(element => (!element.hasAttribute("tabindex") || element.tabIndex >= 0) && !element.closest("[hidden], [aria-hidden='true']"));
}

function changeTextArea(input: HTMLTextAreaElement, value: string) {
  flushSync(() => {
    Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, "value")?.set?.call(input, value);
    input.dispatchEvent(new Event("input", { bubbles: true }));
  });
}

function changeTextInput(input: HTMLInputElement, value: string) {
  flushSync(() => {
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")?.set?.call(input, value);
    input.dispatchEvent(new Event("input", { bubbles: true }));
  });
}
