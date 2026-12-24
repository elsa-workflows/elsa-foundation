import { expect, type Locator, type Page, type Response, type TestInfo } from "@playwright/test";
import { activityDataSupport, attachActivityDataJson, type Capture } from "./activityDataJourneySupport";

const connectionAlias = "Elsa.Activities.Runtime.Core.Models.ConnectionReference";
const declaredNote = "the stored value may differ";

/**
 * A typed variable's declared members complete after `variables.<name>.` in the compact and expanded JavaScript editors
 * (#5677). The host type is the Workbench's Connection reference. An Object variable gets no invented members, hover shows
 * the member with its type and the declared-type note, and the Activity Data chooser still offers the typed variable as a whole value.
 */
export async function typedVariableCompletionJourney(page: Page, info: TestInfo, capture: Capture,
  registerCleanup: (cleanup: () => Promise<void>) => void) {
  const s = await activityDataSupport(page, info, registerCleanup);
  const tooling: { path: string; request: unknown; status: number; response: unknown }[] = [], pending: Promise<void>[] = [];
  const presses: { prefix: string; presses: number }[] = [];
  const stacking: { what: string; hits: string[]; chain: string[] }[] = [];
  const isTooling = (response: Response) => /\/design\/workflows\/expression-tooling\/(completions|hover)$/.test(new URL(response.url()).pathname);
  page.on("response", response => {
    if (!isTooling(response)) return;
    pending.push((async () => {
      tooling.push({ path: new URL(response.url()).pathname, request: response.request().postDataJSON(), status: response.status(),
        response: await response.json().catch(() => null) });
    })());
  });
  registerCleanup(async () => {
    await Promise.all(pending);
    await attachActivityDataJson(info, "typed-completion-proof.json", { sourceSha: process.env.UX_SOURCE_SHA, tooling, presses, stacking });
  });

  const typed = { referenceKey: "conn", name: "conn", type: { alias: connectionAlias, collectionKind: "Single" }, storageDriverType: null };
  const untyped = { referenceKey: "plain", name: "plain", type: { alias: "Object", collectionKind: "Single" }, storageDriverType: null };
  const consumer = s.line(); consumer.inputs = [{ referenceKey: "text", value: { expressionType: "JavaScript", value: "" } }];
  const created = await s.seed("typed completion", s.root([consumer]), [], [typed, untyped]);
  // Open on the backend this session is signed in to.
  const backend = new URL(page.url()).searchParams.get("backend");
  await page.goto(`/workflows/definitions?definition=${created.definition.id}${backend ? `&backend=${encodeURIComponent(backend)}` : ""}`);
  await expect(page.locator('.wf-sequence-step[data-id="consumer"]')).toBeAttached();
  await s.select();
  await expect(page.getByText("Autosaving...", { exact: true })).toHaveCount(0, { timeout: 30_000 });

  const expressionSource = (value: unknown) => typeof value === "string" ? value : (value as { source: string } | null | undefined)?.source;
  const source = async () => expressionSource((await s.stored(created))?.value);
  const list = () => page.locator(".cm-tooltip-autocomplete");
  const options = () => list().getByRole("option");
  type ExpressionRevisions = { documentRevision: string; contextRevision: string };
  function matchesExpressionRequest(response: Response, operation: "completions" | "validate", source: string, revisions?: ExpressionRevisions) {
    const request = response.request();
    if (request.method() !== "POST" || response.url() !== `${process.env.ELSA_WORKBENCH_URL}/design/workflows/expression-tooling/${operation}`) return false;
    const body = request.postDataJSON();
    return body.workflowDraftId === created.draftId && body.nodeId === "consumer" && body.propertyKey === "text" &&
      body.source === source && (!revisions || (body.documentRevision === revisions.documentRevision && body.contextRevision === revisions.contextRevision));
  }
  async function assertExpressionResult(response: Response, message: string): Promise<ExpressionRevisions> {
    expect(response.ok(), message).toBe(true);
    const { documentRevision, contextRevision } = response.request().postDataJSON() as ExpressionRevisions;
    expect(documentRevision, message).toEqual(expect.any(String));
    expect(contextRevision, message).toEqual(expect.any(String));
    const { result } = await response.json();
    expect(result, message).toMatchObject({ isSuccess: true, documentRevision, contextRevision });
    return { documentRevision, contextRevision };
  }
  async function complete(source: string, revisions?: ExpressionRevisions) {
    presses.push({ prefix: source, presses: 1 });
    const pressedAt = Date.now();
    const [response] = await Promise.all([
      page.waitForResponse(response => matchesExpressionRequest(response, "completions", source, revisions) &&
        response.request().timing().startTime >= pressedAt, { timeout: 10_000 }),
      page.keyboard.press("Control+Space")
    ]);
    await assertExpressionResult(response, `Completion for ${source} after one Ctrl+Space press`);
  }
  async function expectConnectionMembers() {
    await expect(list()).toBeVisible();
    await expect(options()).toHaveCount(2);
    for (const name of ["connection", "type"]) {
      const option = options().filter({ has: page.locator(".cm-completionLabel", { hasText: new RegExp(`^${name}$`) }) });
      await expect(option).toHaveCount(1);
      await expect(option.locator(".cm-completionDetail")).toHaveText("String");
    }
    await expect(page.locator(".cm-completionInfo")).toContainText(declaredNote);
    await expect(page.locator(".cm-completionInfo wbr")).toHaveCount(connectionAlias.split(".").length - 1);
    await expect(page.locator(".cm-completionInfo code")).toHaveText(connectionAlias);
    await expectReadable(page.locator(".cm-completionInfo"), "Declared-type note");
    await expectUncovered(page.locator(".cm-completionInfo"), "Declared-type note");
    // The note box belongs to the completion popup; at narrow widths CodeMirror places it over the following options.
    await expectUncovered(list(), "Completion popup");
    // The note never hides an option: each option's centre hits the option itself.
    const hidden = await list().getByRole("option").evaluateAll(items => items.flatMap(item => {
      const rect = item.getBoundingClientRect(), hit = document.elementFromPoint(rect.left + rect.width / 2, rect.top + rect.height / 2);
      return hit && item.contains(hit) ? [] : [`${item.textContent} under ${hit?.className}`];
    }));
    expect(hidden, "Every completion option stays visible beside the note").toEqual([]);
  }
  /** Nothing on the page paints over the popup: every sampled point inside it hits the popup itself. */
  async function expectUncovered(box: ReturnType<Page["locator"]>, what: string) {
    const covered = await box.evaluate(element => {
      const rect = element.getBoundingClientRect(), hits: string[] = [];
      const xs = [rect.left + 3, rect.left + rect.width / 4, rect.left + rect.width / 2, rect.right - rect.width / 4, rect.right - 3];
      const ys = [rect.top + 3, rect.top + rect.height / 2, rect.bottom - 3];
      for (const x of xs) for (const y of ys) {
        const hit = document.elementFromPoint(x, y);
        // A point outside the viewport hits nothing, so the user cannot see that part of the popup either.
        if (!hit || !element.contains(hit)) hits.push(`${Math.round(x)},${Math.round(y)} ${hit ? `${hit.tagName.toLowerCase()}.${[...hit.classList].join(".")}` : "off-screen"}`);
      }
      const chain: string[] = [];
      for (let node: Element | null = element; node; node = node.parentElement) {
        const style = getComputedStyle(node);
        const traits = [["z", style.zIndex], ["pos", style.position], ["transform", style.transform], ["isolation", style.isolation],
          ["contain", style.contain], ["opacity", style.opacity], ["filter", style.filter], ["willChange", style.willChange]]
          .filter(([key, value]) => !["auto", "none", "static", "normal", "1"].includes(value) || key === "z" && value !== "auto");
        if (traits.length) chain.push(`${node.tagName.toLowerCase()}.${[...node.classList].join(".")} ${traits.map(t => t.join("=")).join(" ")}`);
      }
      return { hits, chain };
    });
    stacking.push({ what, ...covered });
    expect(covered.hits, `${what} is not covered by other page content`).toEqual([]);
  }
  /** The long dotted alias wraps inside its box, and the box stays inside the viewport. */
  async function expectReadable(box: ReturnType<Page["locator"]>, what: string) {
    const fit = await box.evaluate(element => {
      const rect = element.getBoundingClientRect(), overflows = [element, ...element.querySelectorAll("*")]
        .filter(node => node.scrollWidth > node.clientWidth + 1 && getComputedStyle(node).overflowX !== "auto").length;
      return { left: rect.left, right: rect.right, width: innerWidth, overflows };
    });
    expect(fit.overflows, `${what} has no clipped text`).toBe(0);
    expect(fit.left, `${what} starts inside the viewport`).toBeGreaterThanOrEqual(0);
    // CodeMirror sizes a narrow info box to end at the viewport edge, measured inside the list's 1px border.
    expect(fit.right, `${what} ends inside the viewport`).toBeLessThanOrEqual(fit.width + 1);
  }

  // Compact editor: the typed variable's members, each with its type and the declared-type note.
  // Hold the rich editor chunk back, so the first text lands in the fallback textarea and is carried across the
  // promotion to CodeMirror (#5886).
  const richEditorChunk = /\/CodeMirrorStudioCodeEditor-[^/]*\.js(\?|$)/;
  let releaseRichEditor!: () => void;
  const richEditorHeld = new Promise<void>(resolve => { releaseRichEditor = resolve; });
  await page.route(richEditorChunk, async route => { await richEditorHeld; await route.continue(); });
  await page.getByRole("button", { name: "JavaScript expression. Activate to edit.", exact: true }).click();
  const compact = page.getByRole("textbox", { name: "JavaScript expression", exact: true });
  await expect(compact).toBeFocused();
  await expect(page.locator(".studio-code-editor-input-compact")).toBeFocused();
  await page.keyboard.insertText("variables.conn");
  await expect(page.locator(".studio-code-editor-input-compact")).toHaveValue("variables.conn");
  // Watch focus at the moment the fallback leaves the page: keystrokes in a gap before CodeMirror focuses are lost.
  await page.evaluate(() => {
    const field = document.querySelector(".studio-code-editor-input-compact")!.closest("[data-studio-code-editor]")!;
    const record: string[] = [];
    (window as unknown as { promotionFocus: string[] }).promotionFocus = record;
    const observer = new MutationObserver(() => {
      if (document.querySelector(".studio-code-editor-input-compact")) return;
      const active = document.activeElement;
      record.push(active && field.contains(active) ? "editor" : active?.tagName.toLowerCase() ?? "none");
      observer.disconnect();
    });
    observer.observe(field, { childList: true, subtree: true });
  });
  releaseRichEditor();
  await expect(page.locator(".cm-content")).toBeVisible();
  expect(await page.evaluate(() => (window as unknown as { promotionFocus: string[] }).promotionFocus),
    "Focus stays in the field when CodeMirror replaces the fallback").toEqual(["editor"]);
  await page.unroute(richEditorChunk);
  await expect(compact).toHaveText("variables.conn");
  await expect.poll(source).toBe("variables.conn");
  await expect(page.getByText("Autosaving...", { exact: true })).toHaveCount(0, { timeout: 30_000 });
  await page.keyboard.press(".");
  await expect.poll(source).toBe("variables.conn.");
  await expect(page.getByText("Autosaving...", { exact: true })).toHaveCount(0, { timeout: 30_000 });
  await expectConnectionMembers();
  await capture(page, info, "typed-compact-completion");

  // The explicit shortcut should still answer with one press after autosave.
  await page.keyboard.press("Escape");
  await expect(list()).toHaveCount(0);
  await complete("variables.conn.");
  await expectConnectionMembers();

  // Applying a member inserts only its name and is saved like typed text.
  const [save] = await Promise.all([
    page.waitForResponse(response => response.request().method() === "PUT" &&
      new URL(response.url()).pathname === `/design/workflows/drafts/${created.draftId}`, { timeout: 30_000 }),
    (async () => {
      await options().filter({ has: page.locator(".cm-completionLabel", { hasText: /^connection$/ }) }).click();
      await expect(list()).toHaveCount(0);
      await expect(compact).toHaveText("variables.conn.connection");
    })()
  ]);
  expect(save.ok(), "Studio saved the applied completion").toBe(true);
  expect(await source()).toBe("variables.conn.connection");
  await expectNoOverscroll(compact, "Applied member");
  await expect(page.getByText("Autosaving...", { exact: true })).toHaveCount(0, { timeout: 30_000 });
  await capture(page, info, "typed-member-applied");

  // Hover on the applied member shows its type and the declared-type note.
  const box = await compact.evaluate(content => {
    const walker = document.createTreeWalker(content, NodeFilter.SHOW_TEXT);
    for (let node = walker.nextNode(); node; node = walker.nextNode()) {
      const at = node.textContent!.lastIndexOf("connection");
      if (at < 0) continue;
      const range = document.createRange(); range.setStart(node, at + 2); range.setEnd(node, at + 6);
      const rect = range.getBoundingClientRect(); return { x: rect.x + rect.width / 2, y: rect.y + rect.height / 2 };
    }
    return null;
  });
  expect(box, "The applied member is rendered").toBeTruthy();
  const hovered = page.waitForResponse(response => isTooling(response) && response.url().endsWith("/hover"));
  await page.mouse.move(box!.x, box!.y);
  expect((await hovered).ok()).toBe(true);
  const hover = page.locator(".cm-tooltip-hover .studio-code-editor-hover");
  await expect(hover).toContainText("connection: String");
  await expect(hover).toContainText(declaredNote);
  await expect.poll(() => hover.locator("wbr").count()).toBeGreaterThan(0);
  await expectReadable(page.locator(".cm-tooltip-hover"), "Hover");
  await expectUncovered(page.locator(".cm-tooltip-hover"), "Hover");
  await capture(page, info, "typed-member-hover");
  await page.mouse.move(0, 0);
  await expect(hover).toHaveCount(0);

  // An Object variable has no declared members, so the explicit request lists nothing.
  await compact.press("ControlOrMeta+End");
  const plainSource = "variables.conn.connection + variables.plain.";
  const [plainSave] = await Promise.all([
    page.waitForResponse(response => {
      const request = response.request();
      if (request.method() !== "PUT" || response.url() !== `${process.env.ELSA_WORKBENCH_URL}/design/workflows/drafts/${created.draftId}`) return false;
      const binding = s.binding(request.postDataJSON());
      return binding?.expressionType === "JavaScript" && expressionSource(binding.value) === plainSource;
    }, { timeout: 30_000 }),
    page.keyboard.insertText(" + variables.plain.")
  ]);
  expect(plainSave.ok(), "Studio saved the untyped variable expression").toBe(true);
  const acknowledgedAt = Date.now();
  // Autosave refreshes the editor's context. Wait for validation of this source in the refreshed context
  // before requesting a separate keyboard completion.
  const [plainValidation] = await Promise.all([
    page.waitForResponse(response => matchesExpressionRequest(response, "validate", plainSource) &&
      response.request().timing().startTime >= acknowledgedAt, { timeout: 10_000 }),
    (async () => {
      expect(await source()).toBe(plainSource);
      await expect(page.getByText("Autosaving...", { exact: true })).toHaveCount(0, { timeout: 30_000 });
    })()
  ]);
  const plainRevisions = await assertExpressionResult(plainValidation, "The saved expression has a refreshed editor context");
  await complete(plainSource, plainRevisions);
  await expect(page.getByRole("status").filter({ hasText: /^No suggestions$/ })).toBeVisible();
  await expect(list()).toHaveCount(0);
  await capture(page, info, "untyped-no-members");

  // Expanded editor: the same members for the typed variable.
  await page.getByRole("button", { name: "Open expanded Text editor", exact: true }).click();
  const expanded = page.getByRole("dialog", { name: "Text", exact: true });
  const large = expanded.locator(".cm-content");
  await expect(large).toBeFocused();
  await large.press("ControlOrMeta+End");
  await page.keyboard.insertText(" + variables.conn.");
  const expandedSource = "variables.conn.connection + variables.plain. + variables.conn.";
  await expect.poll(source).toBe(expandedSource);
  await expect(page.getByText("Autosaving...", { exact: true })).toHaveCount(0, { timeout: 30_000 });
  await complete(expandedSource);
  await expectConnectionMembers();
  await expect(expanded.locator(".js-expression-expanded .studio-code-editor")).toHaveCSS("outline-style", "solid");
  await expect(expanded.locator(".cm-editor")).toHaveCSS("outline-style", "none");
  await expect.poll(() => expanded.locator(".studio-code-editor-diagnostics").evaluate(panel =>
    parseFloat(getComputedStyle(panel).paddingInlineStart))).toBeGreaterThan(0);
  const conversion = expanded.locator(".wf-conversion-caption");
  await expect(conversion).toHaveText("Expression result → String");
  await expectReadable(conversion, "Conversion caption");
  // A long line scrolls inside the editor; the dialog's own header and controls stay in place.
  const sideways = await expanded.evaluate(dialog => [dialog, ...dialog.querySelectorAll("*")]
    .filter(node => node.scrollLeft > 0 && !node.classList.contains("cm-scroller"))
    .map(node => `${node.tagName.toLowerCase()}.${[...node.classList].join(".")} scrollLeft=${node.scrollLeft}`));
  expect(sideways, "Only the editor scrolls sideways").toEqual([]);
  await capture(page, info, "typed-expanded-completion");
  await page.keyboard.press("Escape");
  await expect(list()).toHaveCount(0);

  // The Activity Data chooser offers the whole variable while the JavaScript editor provides advisory members.
  await page.keyboard.insertText(" + ");
  const beforeInsert = `${expandedSource} + `;
  await expect.poll(source).toBe(beforeInsert);
  await expect(page.getByText("Autosaving...", { exact: true })).toHaveCount(0, { timeout: 30_000 });
  await expanded.getByRole("button", { name: "Insert data", exact: true }).press("Enter");
  const chooser = page.getByRole("dialog", { name: "Choose data for Text", exact: true });
  const variables = chooser.getByRole("listbox", { name: "Variables", exact: true });
  const variable = variables.getByRole("option", { name: `conn ${connectionAlias}`, exact: true });
  await expect(variable).toBeVisible();
  const type = variable.locator(".wf-data-chooser-option-type");
  await expect(type).toHaveText(connectionAlias);
  await expectReadable(type, "Variable type");
  await expect(variables.getByRole("option", { name: "plain Any", exact: true })).toBeVisible();
  await capture(page, info, "chooser-typed-variable");
  await s.chooseWholeExpressionSource(created, variable);
  await expect(large).toBeFocused();
  type Stored = { source: string; parameters: Record<string, { kind: string; variableKey?: string }> };
  const inserted = async () => {
    const value = (await s.stored(created))?.value;
    if (typeof value === "string") return null;
    const definition = value as Stored;
    const alias = Object.entries(definition.parameters ?? {}).find(([, parameter]) => parameter.kind === "Variable" && parameter.variableKey === "conn")?.[0];
    return alias && definition.source === `${beforeInsert}args.${alias}` ? alias : null;
  };
  await expect.poll(inserted, { message: "The conn variable is saved with a source-based parameter name" }).toBe("conn");
  await expect(page.getByText("Autosaving...", { exact: true })).toHaveCount(0, { timeout: 30_000 });
  await expect(large).toHaveText(`${beforeInsert}args.conn`);
  // The editor scrolls to the inserted reference, so its end is on screen at narrow widths too.
  await expect.poll(() => expanded.locator(".cm-scroller").evaluate(scroller => {
    const lines = scroller.querySelectorAll(".cm-line"), line = lines[lines.length - 1];
    const range = document.createRange(); range.selectNodeContents(line);
    const end = range.getBoundingClientRect().right, visible = scroller.getBoundingClientRect();
    return end > visible.left && end <= visible.right + 1;
  }), { message: "The end of the inserted reference is inside the editor's visible area" }).toBe(true);
  await capture(page, info, "chooser-typed-variable-whole");
}

/** A field scrolled sideways shows its text ending near its right edge, not a fragment followed by blank space. */
async function expectNoOverscroll(editor: Locator, what: string) {
  await expect.poll(() => editor.evaluate(content => {
    const scroller = content.closest(".cm-scroller")!, line = content.querySelector(".cm-line")!;
    if (scroller.scrollLeft === 0) return true;
    const range = document.createRange(); range.selectNodeContents(line);
    const end = range.getBoundingClientRect().right, visible = scroller.getBoundingClientRect();
    return end <= visible.right + 1 && end >= visible.right - 24;
  }), { message: `${what}: a scrolled field ends its text at its right edge` }).toBe(true);
}
