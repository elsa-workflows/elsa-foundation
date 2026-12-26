import { expect, type Locator, type Page, type TestInfo } from "@playwright/test";
import { activityDataSupport, attachActivityDataJson, wireIdentity, type Binding, type Capture, type Created } from "./activityDataJourneySupport";
import { chooseFieldAction } from "../fieldMenu";
import { expectSaved } from "../workflowEditor";

type Parameter = { kind: string; [key: string]: unknown };
type Definition = { language: string; source: string; resultType: { alias: string; collectionKind?: string }; parameters: Record<string, Parameter>;
  options: unknown; capabilityProfile: string; metadata?: unknown; [field: string]: unknown };

/** Actual installed adapters → portable carrier → save/Code Apply → publish → committed consumer input. */
export async function activityExpressionInsertionJourney(page: Page, info: TestInfo, capture: Capture,
  registerCleanup: (cleanup: () => Promise<void>) => void, syntax: "JavaScript" | "Liquid") {
  const s = await activityDataSupport(page, info, registerCleanup);
  const composition = process.env.UX_ACTIVITY_DATA_COMPOSITION ?? "normal";
  expect(["normal", "member-reads-off"]).toContain(composition);
  if (composition === "member-reads-off") expect(syntax).toBe("JavaScript");
  // Owner decision (17 Nov): with member reads off, expression insertion offers whole values only, as the
  // native chooser does. The author writes the same member access by hand, so the expression and its result match normal.
  const wholeOnly = composition === "member-reads-off";
  const { contexts, settleContext } = s;
  const insertions: unknown[] = [];
  registerCleanup(() => attachActivityDataJson(info, "expression-data-proof.json", { sourceSha: process.env.UX_SOURCE_SHA, syntax, composition, contexts, insertions }));
  const producerVersion = await s.version("Fixture.GetCustomer");
  const declared = { referenceKey: "suffix-key", name: "suffix", displayName: "Suffix", category: null,
    type: { alias: "String", collectionKind: "Single" }, storageDriverType: null, isNullable: false, isRequired: true };
  const variable = { referenceKey: "escaped-payload", name: "Escaped payload", type: { alias: "Object", collectionKind: "Single" },
    storageDriverType: "elsa.json", default: { expressionType: "Object", value: JSON.stringify({ "a.b": { "": "escaped-id" } }) } };
  const consumer = await s.observer(); consumer.inputs = [{ referenceKey: "text", value: { expressionType: syntax, value: "" } }];
  const created = await s.seed(`expression ${syntax}`, s.root([{ nodeId: "producer", activityVersionId: producerVersion, inputs: [], outputs: [] }, consumer, s.observed()]),
    [declared], [variable], [s.observedOutput]);
  expect(await s.stored(created), "The expression starts as an unfinished draft").toEqual({ expressionType: syntax, value: "" });
  const button = () => page.getByRole("button", { name: "Insert data", exact: true });
  const chooser = () => page.getByRole("dialog", { name: "Choose data for Text", exact: true });
  const content = () => page.locator(".cm-content");
  // Where the end of an editor's last line sits in its scroller: whether the line overflows it, and whether the end shows.
  const lineEnd = (editor: Locator) => editor.evaluate(element => {
    const scroller = element.closest(".cm-scroller")!, box = scroller.getBoundingClientRect(), range = document.createRange();
    range.selectNodeContents(element.querySelector(".cm-line:last-child")!);
    const end = range.getBoundingClientRect().right;
    return { overflows: scroller.scrollWidth > scroller.clientWidth, endVisible: end > box.left && end <= box.right + 0.5 };
  });
  // #6387: opened from the compact editor, the chooser sits above or below its source line and never covers it.
  async function chooserClearOfSourceLine() {
    await expect.poll(async () => {
      // The popover box is the dialog panel's parent; the panel itself scrolls inside it and can be taller.
      const line = await page.locator(".studio-code-editor-compact:has(.wf-expression-insert-data) .cm-editor").boundingBox(),
        panel = await chooser().locator("xpath=..").boundingBox();
      return !!line && !!panel && (panel.y + panel.height <= line.y + 0.5 || panel.y >= line.y + line.height - 0.5);
    }, { message: "Choose data leaves the compact source line visible" }).toBe(true);
  }
  const value = async () => (await s.stored(created))?.value as Definition;
  const source = async () => { const stored = (await s.stored(created))?.value; return typeof stored === "string" ? stored : (stored as Definition).source; };
  async function settled(expected: string) {
    await expect.poll(source).toBe(expected);
    await expectSaved(page);
  }
  async function openChooser() {
    await button().press("Enter");
    await expect(chooser().getByRole("option").first()).toBeFocused();
    if (await button().evaluate(element => !!element.closest(".studio-code-editor-compact"))) await chooserClearOfSourceLine();
  }
  async function noMemberNavigation() {
    await expect(chooser().getByRole("option").first()).toBeVisible();
    await expect(chooser().locator("[role='option'] svg.lucide-chevron-right")).toHaveCount(0);
    await expect(chooser().getByRole("navigation", { name: "Member path", exact: true })).toHaveCount(0);
    await expect(chooser().getByRole("listbox", { name: "Members", exact: true })).toHaveCount(0);
    await expect(chooser().getByRole("textbox", { name: "Member name", exact: true })).toHaveCount(0);
  }
  async function insert(alias: string, path: string[], action: () => Promise<void>, expectedSource: string) {
    const before = await s.stored(created);
    await settleContext();
    const start = contexts.length;
    await openChooser(); await action();
    await expect(chooser()).toHaveCount(0); await expect(content()).toBeFocused(); await settled(expectedSource); await settleContext();
    const after = await s.stored(created), definition = after!.value as Definition, bound = definition.parameters[alias];
    const admission = contexts.slice(start).find(item => item.request.definitionId === created.definition.id && item.request.nodeId === "consumer" && item.request.inputKey === "text" &&
      item.request.query?.expressionType === syntax && wireIdentity(item.request.query.memberPath ?? []) === wireIdentity(path) &&
      wireIdentity(item.request.query.parameterSource) === wireIdentity(bound) && ["supported", "empty"].includes(item.response.state) &&
      item.request.documentRevision === item.response.documentRevision && !!item.request.expectedSnapshotHash && item.request.expectedSnapshotHash === item.response.snapshotHash &&
      item.response.analysis?.expressionParametersEnabled === true && item.response.analysis.expressionType === syntax &&
      item.response.analysis.sources.some(offer => wireIdentity(offer.parameterSource) === wireIdentity(bound) && wireIdentity(offer.parameterPath) === wireIdentity(path)));
    expect(admission, "Fresh exact canonical parameter/path offer for the pre-insertion snapshot").toBeTruthy();
    const beforeInput = admission!.request.snapshot.rootActivity.structure!.payload.activities.find(node => node.nodeId === "consumer")!.inputs.find(input => input.referenceKey === "text")!.value;
    expect(beforeInput).toEqual(before);
    expect(definition).toMatchObject({ language: syntax, resultType: { alias: "String" }, capabilityProfile: "binding-readonly-v1" });
    expect(admission!.response.analysis!.memberReadsEnabled).toBe(composition !== "member-reads-off");
    insertions.push({ definitionId: created.definition.id, alias, path, parameter: bound, before, after, admission });
  }
  await s.open(created); await expect(button()).toBeEnabled();
  const before = await s.stored(created), writes = s.writes();
  await openChooser(); if (wholeOnly) await noMemberNavigation();
  await capture(page, info, "expression-sources"); await page.keyboard.press("Escape");
  await expect(chooser()).toHaveCount(0); await expect(button()).toBeFocused();
  expect(await s.stored(created)).toEqual(before); expect(s.writes()).toBe(writes);
  await capture(page, info, "expression-cancelled");
  let text = wholeOnly ? "args.data" : syntax === "JavaScript" ? 'args.data["customerId"]' : '{{ data["customerId"] }}';
  await insert("data", wholeOnly ? [] : ["customerId"], async () => {
    // Choosing the Customer object inserts it whole when member reads are off; no member view opens.
    await chooser().getByRole("option").filter({ has: page.locator(".wf-data-chooser-option-label", { hasText: /› Customer$/ }) }).press("Enter");
    if (!wholeOnly) await chooser().getByRole("option", { name: /^customerId/ }).press("Enter");
  }, text);
  expect((await value()).parameters.data).toMatchObject({ kind: "ActivityResult", producerNodeId: "producer", projectionKey: "Customer" });
  const selected = await s.stored(created);
  await content().press("ControlOrMeta+z"); await expect.poll(() => s.stored(created)).toEqual(before);
  const mac = await page.evaluate(() => /Mac/.test(navigator.platform));
  await content().press(mac ? "Meta+Shift+z" : "Control+y"); await expect.poll(() => s.stored(created)).toEqual(selected);
  await s.history(created, before, selected); await capture(page, info, "expression-history");
  // Expanding really unmounts the compact editor. Its parked session owns the cursor/history continuity.
  await page.getByRole("button", { name: "Open expanded Text editor", exact: true }).click();
  const expanded = page.getByRole("dialog", { name: "Text", exact: true });
  await expect(expanded.locator(".cm-content")).toBeFocused();
  // The pickers open above the editor dialog, and Escape closes them before the dialog.
  const syntaxPicker = expanded.getByRole("button", { name: "Text expression syntax", exact: true }), otherSyntax = page.getByRole("option", { name: "Literal", exact: true });
  await syntaxPicker.click(); await otherSyntax.click({ trial: true }); await capture(page, info, "expression-expanded-syntax");
  await page.keyboard.press("Escape"); await expect(otherSyntax).toHaveCount(0); await expect(syntaxPicker).toBeFocused();
  await openChooser(); await chooser().getByRole("option").first().click({ trial: true }); await capture(page, info, "expression-expanded-sources");
  await page.keyboard.press("Escape"); await expect(chooser()).toHaveCount(0); await expect(button()).toBeFocused();
  // The caret is still where the insertion left it: in Liquid that is before the closing " }}", where a filter goes.
  await expect(expanded).toBeVisible(); await content().focus();
  if (syntax === "JavaScript") {
    const typed = `${wholeOnly ? '["customerId"]' : ""}.toUpperCase() + "-" + `;
    await page.keyboard.insertText(typed); text += typed;
  }
  else { await page.keyboard.insertText(" | upcase"); text = '{{ data["customerId"] | upcase }}'; await content().press("ControlOrMeta+End"); await page.keyboard.insertText("-"); text += "-"; }
  await settled(text);
  const suffixBefore = await s.stored(created);
  text += syntax === "JavaScript" ? "args.data2" : "{{ data2 }}";
  await insert("data2", [], async () => {
    if (wholeOnly) await noMemberNavigation();
    await chooser().getByRole("group", { name: "Workflow inputs", exact: true }).getByRole("option", { name: /Suffix/ }).press("Enter");
    if (wholeOnly) return;
    const whole = chooser().getByRole("button", { name: "Use whole value", exact: true });
    await expect(whole).toBeEnabled(); await whole.press("Enter");
  }, text);
  expect((await value()).parameters.data2).toEqual({ kind: "WorkflowRequest", memberKey: "suffix", path: null });
  const suffixAfter = await s.stored(created);
  await expect(expanded.locator(".cm-content")).toBeFocused();
  // Moving the caret, as an author does, records it in history, so Redo restores it inside the insertion (before Liquid's " }}").
  await content().press("ArrowLeft"); await content().press("ArrowRight"); await content().press("ControlOrMeta+z");
  await expect.poll(() => s.stored(created)).toEqual(suffixBefore);
  await expect(content()).toHaveText((suffixBefore!.value as Definition).source);
  await content().press(mac ? "Meta+Shift+z" : "Control+y");
  await expect.poll(() => s.stored(created)).toEqual(suffixAfter); await expect(content()).toHaveText(text);
  // #6386: Redo restores the caret inside the insertion and still reveals the insertion's end. At narrow widths the line
  // overflows the expanded editor, so there the check depends on the scroll.
  await expect.poll(() => lineEnd(expanded.locator(".cm-content")), { message: "The end of the redone insertion is visible in the expanded editor" })
    .toMatchObject(page.viewportSize()!.width < 768 ? { overflows: true, endVisible: true } : { endVisible: true });
  await capture(page, info, "expression-expanded");
  await expanded.getByRole("button", { name: "Close Text editor", exact: true }).click();
  await expect(expanded).toHaveCount(0); await expect(page.getByRole("button", { name: "Open expanded Text editor", exact: true })).toBeFocused();
  const preview = page.locator(".studio-code-editor-preview"); if (await preview.isVisible()) await preview.click();
  await expect(content()).toBeFocused(); await content().press("ControlOrMeta+End");
  await page.keyboard.insertText(syntax === "JavaScript" ? ' + "-" + ' : "-"); text += syntax === "JavaScript" ? ' + "-" + ' : "-"; await settled(text);
  text += wholeOnly ? "args.escapedPayload" : syntax === "JavaScript" ? 'args.escapedPayload["a.b"][""]' : '{{ escapedPayload["a.b"][""] }}';
  await insert("escapedPayload", wholeOnly ? [] : ["a.b", ""], async () => {
    const payload = chooser().getByRole("group", { name: "Variables", exact: true }).getByRole("option", { name: /Escaped payload/ });
    if (wholeOnly) {
      // Member-reads-off has no member view to capture: this state is the whole variable offered with no way into "a.b".
      await noMemberNavigation(); await expect(payload).toBeVisible();
      await chooserClearOfSourceLine(); await capture(page, info, "expression-escaped-member");
      await payload.press("Enter"); return;
    }
    await payload.press("Enter");
    const member = chooser().getByRole("textbox", { name: "Member name", exact: true });
    await expect(member).toBeEnabled(); await member.fill("a.b"); await member.press("Enter");
    await expect(chooser().getByRole("navigation", { name: "Member path", exact: true })).toContainText('"a.b"');
    const empty = chooser().getByRole("button", { name: "Open empty member", exact: true });
    await expect(empty).toBeEnabled(); await empty.press("Enter");
    await expect(chooser().getByRole("navigation", { name: "Member path", exact: true })).toContainText('""');
    await expect(chooser().getByRole("button", { name: "Use this value", exact: true })).toBeEnabled();
    await chooserClearOfSourceLine(); await capture(page, info, "expression-escaped-member");
    await chooser().getByRole("button", { name: "Use this value", exact: true }).press("Enter");
  }, text);
  // #4741: the compact line reveals the end of the insertion, Liquid's " }}" after the caret included. It is not clipped
  // by the scroller or left under the field's syntax and expand buttons. The line must overflow the field, so the check
  // depends on the scroll and not on a line that fits.
  await expect.poll(() => lineEnd(content()), { message: "The end of the inserted text is visible in the overflowing compact editor" })
    .toEqual({ overflows: true, endVisible: true });
  if (wholeOnly) { await page.keyboard.insertText('["a.b"][""]'); text += '["a.b"][""]'; await settled(text); }
  expect((await value()).parameters.escapedPayload).toEqual({ kind: "Variable", declaringScopeNodeId: "workflow", variableKey: "escaped-payload" });
  expect(Object.keys((await value()).parameters)).toEqual(["data", "data2", "escapedPayload"]);
  await capture(page, info, "expression-transformed");
  const authored = await s.stored(created); await s.codeApply(created); await expect.poll(() => s.stored(created)).toEqual(authored);
  await capture(page, info, "expression-reopened");
  const result = await s.publishRun(created, "CUST-1042-tail-escaped-id", { suffix: "tail" }, true, "expression");
  await capture(page, info, "expression-completed");
  await s.captureCommittedRun(created, result, capture, "expression-run");
  const viewport = page.viewportSize()!; await page.setViewportSize({ width: 320, height: 900 }); await s.open(created);
  await openChooser(); await capture(page, info, "expression-320"); await page.keyboard.press("Escape"); await expect(button()).toBeFocused();
  expect(await s.stored(created)).toEqual(authored); await page.setViewportSize(viewport);
}

/** Actual minimal backend AND editor absence. Authored carriers are inspected, never executed without their evaluator. */
export async function expressionModulePreservationJourney(page: Page, info: TestInfo, capture: Capture,
  registerCleanup: (cleanup: () => Promise<void>) => void) {
  expect(process.env.UX_ACTIVITY_DATA_COMPOSITION).toBe("minimal");
  const s = await activityDataSupport(page, info, registerCleanup), preserved: unknown[] = [];
  registerCleanup(async () => attachActivityDataJson(info, "expression-preservation-proof.json", { sourceSha: process.env.UX_SOURCE_SHA, composition: "minimal", preserved }));
  for (const syntax of ["JavaScript", "Liquid"] as const) {
    const definition: Definition = { language: syntax, source: syntax === "JavaScript" ? 'args.manual + "-kept"' : '{{ manual | append: "-kept" }}',
      resultType: { alias: "String", collectionKind: "Single" }, parameters: { manual: { kind: "WorkflowRequest", memberKey: "suffix", path: null } },
      options: { preserve: true }, capabilityProfile: "binding-readonly-v1", metadata: { original: "keep" }, futureCarrier: { opaque: ["keep", null, 7] } };
    const conversion = { mode: "profile", profile: { id: "partner.customer-json", version: "3" }, limits: { maxDepth: 8 }, options: { preserved: true } };
    const line = s.line(); line.inputs = [{ referenceKey: "text", value: { expressionType: syntax, value: definition }, conversion, autoEvaluate: false }];
    const created: Created = await s.seed(`missing ${syntax}`, s.root([line]), [{ referenceKey: "suffix-key", name: "suffix", type: { alias: "String", collectionKind: "Single" }, isNullable: false }]);
    const argument = async () => (await s.saved(created)).state.rootActivity.structure!.payload.activities.find(node => node.nodeId === "consumer")!.inputs.find(input => input.referenceKey === "text")!;
    const beforeArgument = await argument();
    expect(beforeArgument).toMatchObject({ referenceKey: "text", conversion, autoEvaluate: false, value: { expressionType: syntax, value: definition } });
    const before: Binding | null = await s.stored(created); expect(before).toEqual({ expressionType: syntax, value: definition });
    await s.open(created); const writes = s.writes();
    await expect(page.getByRole("button", { name: "Insert data", exact: true })).toHaveCount(0);
    await expect(page.locator(".cm-content")).toHaveCount(0);
    // Both the backend descriptor and editor are absent. Do not fabricate an expanded editing capability.
    await expect(page.getByRole("button", { name: "Open expanded Text editor", exact: true })).toHaveCount(0);
    await expect(page.locator(".wf-expression-editor-hint")).toContainText(`No editor is available for ${syntax}`);
    await capture(page, info, `missing-${syntax.toLowerCase()}`);
    await page.getByRole("button", { name: /^Text expression syntax/ }).click();
    await expect(page.getByRole("listbox")).toBeVisible(); await page.keyboard.press("Escape");
    await expect(page.getByRole("listbox")).toHaveCount(0);
    expect(await s.stored(created)).toEqual(before); expect(s.writes()).toBe(writes);
    await s.codeApply(created); expect(await s.stored(created)).toEqual(before); expect(await argument()).toEqual(beforeArgument);
    await capture(page, info, `missing-${syntax.toLowerCase()}-reopened`);
    preserved.push({ syntax, definitionId: created.definition.id, before, after: await s.stored(created), beforeArgument, afterArgument: await argument(), noWritesOpeningOrCancelling: true });
  }
  // Measure the same real source capability/menu/descriptors/graph as the existing basic native mapping control.
  const producer = { nodeId: "producer", activityVersionId: await s.version("Fixture.GetCustomer"), inputs: [], outputs: [] };
  const native = await s.seed("missing modules native control", s.root([producer, s.line()])); await s.open(native); await chooseFieldAction(page, "Text", "Choose data…");
  await expect(s.chooser().getByRole("option").first()).toBeFocused(); await capture(page, info, "missing-native-control");
  // The open chooser covers the syntax menu that assertComposition opens in minimal composition. Close it first.
  await page.keyboard.press("Escape"); await expect(s.chooser()).toHaveCount(0); await expect(s.menu()).toBeFocused();
  await s.assertComposition("Activity output…");
  const viewport = page.viewportSize()!; await page.setViewportSize({ width: 320, height: 900 }); await s.open(native); await chooseFieldAction(page, "Text", "Choose data…");
  await expect(s.chooser().getByRole("option").first()).toBeFocused(); await capture(page, info, "missing-320");
  await page.keyboard.press("Escape"); await expect(s.menu()).toBeFocused(); await page.setViewportSize(viewport);
}
