import { expect, test, type Locator, type Page, type Route } from "@playwright/test";

for (const theme of ["light", "dark"]) {
  for (const width of [1440, 390]) {
    test(`Activity editor opens directly with history disclosed on demand (${theme}, ${width})`, async ({ page }, testInfo) => {
      const state = await mockActivityDefinitionAuthoring(page);
      await mockEditorEntry(page, state);
      await page.setViewportSize({ width, height: 1000 });
      await page.goto(`/?mode=activity-definitions&theme=${theme}`);
      const row = page.getByRole("row", { name: "Open Activity Definition Browser graph activity" });
      await row.focus();
      await row.press("Enter");
      await expect(page.getByLabel("Activity Graph designer")).toBeVisible();
      await expect(page.getByRole("tab", { name: "Overview", exact: true })).toHaveCount(0);
      await expect(page.getByRole("button", { name: "Create parallel draft", exact: true })).toHaveCount(0);
      const history = page.locator(".ad-authoring-history");
      await expect(history).not.toHaveAttribute("open");
      await expect(page.locator(".ad-authoring-advanced")).not.toHaveAttribute("open");
      const moreActions = page.getByRole("button", { name: "More activity actions", exact: true });
      await expect(moreActions).toBeVisible();
      expect(state.draftCreationRequests).toHaveLength(0);
      expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
      await page.screenshot({ path: testInfo.outputPath(`editor-${theme}-${width}.png`) });
      await moreActions.click();
      await expect(history).toBeVisible();
      await history.locator("summary").focus();
      await page.keyboard.press("Enter");
      await expect(history.getByRole("button", { name: "Versions", exact: true })).toBeVisible();
      await page.keyboard.press("Escape");
      await expect(history).not.toHaveAttribute("open");
      await expect(moreActions).toBeFocused();
      await expect(page.locator("details.ad-authoring-more-actions")).not.toHaveAttribute("open");
      await moreActions.click();
      await history.locator("summary").click();
      await history.getByRole("button", { name: "Drafts", exact: true }).click();
      await expect(page.getByRole("tab", { name: "Drafts", exact: true })).toHaveAttribute("aria-selected", "true");
      await page.getByRole("button", { name: "Open editor", exact: true }).click();
      await expect(page.getByLabel("Activity Graph designer")).toBeVisible();
      await page.getByRole("link", { name: /^activity definitions$/i }).click();
      await expect(page.getByRole("row", { name: "Open Activity Definition Browser graph activity" })).toBeVisible();
    });
  }
}

for (const { theme, width, useCatalogDescription } of [
  { theme: "light", width: 1440, useCatalogDescription: false },
  { theme: "dark", width: 360, useCatalogDescription: true }
]) {
  test(`CLR Activity Definition opens its interface and reveals exact ports (${theme}, ${width})`, async ({ page }, testInfo) => {
    const state = await mockActivityDefinitionAuthoring(page);
    await page.setViewportSize({ width, height: 900 });
    await page.addInitScript(() => {
      Object.defineProperty(navigator, "clipboard", {
        value: { writeText: async (text: string) => {
          if (document.body.dataset.blockClipboard) throw new Error("Clipboard unavailable");
          document.body.dataset.copiedSignature = text;
        } }
      });
      Object.defineProperty(document, "execCommand", { value: () => false });
    });
    const description = "Sends an outbound HTTP request and captures the response.";
    const providerKey = "elsa.activity-registry";
    const identity = {
      ...authoringDefinition(),
      displayName: "Send Http Request",
      activityTypeKey: "Elsa.Activities.Http.Activities.SendHttpRequest",
      contentAuthority: { kind: "ProviderSource", authorityKey: providerKey, sourceId: "clr" },
      description: useCatalogDescription ? null : description,
      headVersionId: "newer-clr-version"
    };
    const method = { ...browserContractInput(), referenceKey: "method", name: "Method", isRequired: true, default: { syntax: "Literal", value: "GET" } };
    const contract = {
      contractSchemaVersion: "1",
      inputs: [{ ...browserContractInput(), referenceKey: "url", name: "Url" }, method],
      outputs: [
        { ...browserContractInput(), referenceKey: "status", name: "StatusCode", type: { alias: "Int32?", collectionKind: "Single" } },
        { ...browserContractInput(), referenceKey: "body", name: "ResponseBody", type: { alias: "String", collectionKind: "List" } }
      ],
      outcomes: [{ referenceKey: "timeout", name: "Timeout", isEmitted: true, description: null }]
    };
    await page.route("**/design/activities/definitions/activity-def-browser", route => route.fulfill({
      json: { ...authoringManagementDefinition(state), definition: identity, actions: [] }
    }));
    await page.route("**/design/activities/versions/clr-version", route => route.fulfill({
      json: {
        ...sourceVersionDetail(true), definition: identity, versionId: "clr-version", contract,
        provider: { providerKey, schemaVersion: "1", manifestFingerprint: "sha256:clr" }
      }
    }));
    await page.route(/\/design\/activities\/catalog(?:\?|$)/, route => {
      const includesUnavailable = new URL(route.request().url()).searchParams.get("availability") === "All";
      return route.fulfill({ json: {
        activities: [
          { ...catalogActivity("newer-clr-version", "Send Http Request"), paletteHints: { description: "A different version." } },
          ...(includesUnavailable ? [{ ...catalogActivity("clr-version", "Send Http Request"), available: false, paletteHints: { description } }] : [])
        ]
      } });
    });
    await page.goto(`/?mode=activity-definitions&definition=activity-def-browser&section=editor&version=clr-version&theme=${theme}`);
    const overview = page.getByRole("tab", { name: "Overview", exact: true });
    await expect(overview).toHaveAttribute("aria-selected", "true");
    await expect(page.getByRole("tab", { name: "Designer", exact: true })).toHaveCount(0);
    const panel = page.getByRole("tabpanel", { name: "Overview", exact: true });
    await expect(panel.getByText(description)).toBeVisible();
    await expect(panel.getByText("Implemented in .NET · Read-only in Studio")).toBeVisible();
    await expect(panel.getByText("A different version.")).toHaveCount(0);
    await expect(page.getByText("Implementation payload unavailable")).toHaveCount(0);
    await expect(page.getByText("Implementation editor unavailable")).toHaveCount(0);
    await expect(panel.getByRole("button", { name: "Method Text · Required" })).toBeVisible();
    await expect(panel.getByRole("button", { name: "StatusCode Int32?", exact: true })).toBeVisible();
    await expect(panel.getByRole("button", { name: "ResponseBody List<Text>", exact: true })).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
    await panel.screenshot({ path: testInfo.outputPath(`clr-overview-${theme}-${width}.png`) });
    const copy = panel.getByRole("button", { name: "Copy signature" });
    await page.locator("body").evaluate(body => { body.dataset.blockClipboard = "true"; });
    await copy.click();
    const copyFailure = panel.getByRole("status");
    await expect(copyFailure).toHaveText("Could not copy the signature.");
    await expect(copyFailure).toBeInViewport({ ratio: 1 });
    await page.locator("body").evaluate(body => { delete body.dataset.blockClipboard; });
    await copy.click();
    await expect(panel.getByText("Could not copy the signature.", { exact: true })).toHaveCount(0);
    const copyConfirmation = page.getByRole("group", { name: "Signature copied.", exact: true });
    await expect(copyConfirmation).toBeVisible();
    await copyConfirmation.getByRole("button", { name: "Dismiss notification" }).click();
    await expect(panel.getByText("Signature copied.", { exact: true })).toHaveCount(0);
    await expect(page.locator("body")).toHaveAttribute("data-copied-signature", [
      "activity Elsa.Activities.Http.Activities.SendHttpRequest",
      "  inputs",
      "    Url [key url]: String",
      '    Method [key method]: String (required) = "GET"',
      "  outputs",
      "    StatusCode [key status]: Int32?",
      "    ResponseBody [key body]: List<String>",
      "  outcomes",
      "    Timeout [key timeout]"
    ].join("\n"));

    for (const { name, tab, key } of [
      { name: /^Method /, tab: "Inputs (2)", key: "method" },
      { name: /^ResponseBody /, tab: "Outputs (2)", key: "body" },
      { name: /^Timeout$/, tab: "Outcomes (1)", key: "timeout" }
    ]) {
      await panel.getByRole("button", { name }).press("Enter");
      await expect(page.getByRole("tab", { name: tab, exact: true })).toHaveAttribute("aria-selected", "true");
      const details = page.locator(`[data-contract-selected="true"][data-contract-reference-key="${key}"]`);
      await expect(details).toBeFocused();
      await expect(details.getByRole("textbox", { name: "Description" })).toBeDisabled();
      await overview.click();
    }
    expect(state.draftCreationRequests).toHaveLength(0);
  });
}

for (const theme of ["light", "dark"]) {
  for (const width of [1440, 390]) {
    test(`Activity Definition graph chrome stays joined around diagnostics (${theme}, ${width})`, async ({ page }, testInfo) => {
      const state = await mockActivityDefinitionAuthoring(page);
      await page.setViewportSize({ width, height: 1000 });
      await createBrowserActivity(page, theme);
      state.validationMode = "valid";
      await page.getByRole("button", { name: "Validate saved revision", exact: true }).click();
      await expect(page.getByRole("button", { name: "More activity actions", exact: true })).toBeFocused();
      const advancedDetails = page.locator("details.ad-authoring-advanced").first();
      const advancedSummary = advancedDetails.locator(":scope > summary");
      await advancedSummary.focus();
      await page.keyboard.press("Enter");
      await expect(advancedDetails).toHaveJSProperty("open", false);
      await advancedSummary.evaluate(element => (element as HTMLElement).blur());

      const editor = page.locator(".ad-draft-editor");
      const workspace = page.locator(".ad-graph-workspace");
      const diagnostics = page.locator(".ad-diagnostics-panel");
      const details = diagnostics.locator(":scope > details");
      await expect(diagnostics).toBeVisible();
      await expect(editor).toHaveClass(/is-graph-designer/);
      await expect(details).not.toHaveAttribute("open");
      await expect(editor).toHaveClass(/wf-editor/);
      await expect(editor).toHaveCSS("border-top-width", "0px");
      await expect(editor).toHaveCSS("border-radius", "0px");
      await expect(workspace).toHaveClass(/wf-editor-body/);
      await expect(workspace).toHaveCSS("border-top-width", "0px");
      await expect(workspace).toHaveCSS("border-radius", "0px");
      const toolbar = page.locator(".ad-draft-editor-toolbar > .wf-editor-toolbar");
      const authoringViews = page.getByRole("tablist", { name: "Activity Definition authoring views" });
      const designerTab = authoringViews.getByRole("tab", { name: "Designer", exact: true });
      const inputsTab = authoringViews.getByRole("tab", { name: /^Inputs/ });
      const publicationTrigger = page.locator(".studio-split-button-primary");
      await expect(publicationTrigger).toBeVisible();
      // The button fades from its busy color, so only a settled reading counts.
      const publicationContrast = () => publicationTrigger.evaluate(element => {
        const canvas = document.createElement("canvas");
        canvas.width = canvas.height = 1;
        const context = canvas.getContext("2d")!;
        const luminance = (color: string) => {
          context.clearRect(0, 0, 1, 1);
          context.fillStyle = color;
          context.fillRect(0, 0, 1, 1);
          const channels = [...context.getImageData(0, 0, 1, 1).data].slice(0, 3).map(channel => {
            const value = channel / 255;
            return value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4;
          });
          return channels[0] * 0.2126 + channels[1] * 0.7152 + channels[2] * 0.0722;
        };
        const style = getComputedStyle(element);
        const foreground = luminance(style.color);
        const background = luminance(style.backgroundColor);
        const ratio = (Math.max(foreground, background) + 0.05) / (Math.min(foreground, background) + 0.05);
        const settled = !element.getAnimations().some(animation => animation instanceof CSSTransition);
        return settled ? ratio : 0;
      });
      await expect.poll(publicationContrast).toBeGreaterThanOrEqual(4.5);
      const canvas = page.locator(".ad-graph-canvas");
      const canvasTabs = canvas.locator(".ad-authoring-canvas-tabs");
      const centerContent = canvas.locator(".ad-graph-center-content");
      const centerView = canvas.locator(".ad-graph-authoring-view-host");
      const designerPanel = centerContent.getByRole("tabpanel", { name: "Designer" });
      const paletteSearch = page.getByRole("searchbox", { name: "Search activity palette", includeHidden: true });
      const palette = page.locator(".wf-palette");
      const inspector = page.locator(".wf-inspector");
      await expect(palette).toHaveCount(1);
      await expect(inspector).toHaveCount(1);
      await palette.evaluate(element => element.setAttribute("data-view-switch-sentinel", "mounted"));
      await inspector.evaluate(element => element.setAttribute("data-view-switch-sentinel", "mounted"));
      await expect(canvasTabs.locator(".ad-authoring-view-tabs")).toBeVisible();
      if (width > 600) await paletteSearch.fill("Sequence");
      const toolbarBounds = (await toolbar.boundingBox())!;
      const tabsBounds = (await canvasTabs.locator(".ad-authoring-view-tabs").boundingBox())!;
      const canvasBounds = (await canvas.boundingBox())!;
      expect(tabsBounds.y).toBeGreaterThanOrEqual(toolbarBounds.y + toolbarBounds.height - 1);
      expect(tabsBounds.x).toBeGreaterThanOrEqual(canvasBounds.x);
      expect(tabsBounds.x + tabsBounds.width).toBeLessThanOrEqual(canvasBounds.x + canvasBounds.width + 1);
      const widths = await page.evaluate(() => {
        const editorBounds = document.querySelector(".ad-draft-editor.is-graph-designer")!.getBoundingClientRect();
        const diagnosticsBounds = document.querySelector(".ad-diagnostics-panel")!.getBoundingClientRect();
        return { editorLeft: editorBounds.left, editorRight: editorBounds.right, diagnosticsLeft: diagnosticsBounds.left, diagnosticsRight: diagnosticsBounds.right };
      });
      expect(Math.abs(widths.editorLeft - widths.diagnosticsLeft)).toBeLessThanOrEqual(1);
      expect(Math.abs(widths.editorRight - widths.diagnosticsRight)).toBeLessThanOrEqual(1);
      expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
      await page.screenshot({ path: testInfo.outputPath(`graph-chrome-${theme}-${width}-collapsed.png`) });

      const diagnosticsSummary = details.locator(":scope > summary");
      await diagnosticsSummary.focus();
      await page.keyboard.press("Enter");
      await expect(details).toHaveAttribute("open", "");
      await expect(diagnostics.getByText("Valid draft")).toBeVisible();
      await diagnosticsSummary.evaluate(element => (element as HTMLElement).blur());
      await page.screenshot({ path: testInfo.outputPath(`graph-chrome-${theme}-${width}-expanded.png`) });

      await designerTab.focus();
      await page.keyboard.press("ArrowRight");
      await expect(inputsTab).toBeFocused();
      await expect(inputsTab).toHaveAttribute("aria-selected", "true");
      await expect(editor).toHaveClass(/is-graph-designer/);
      await expect(canvasTabs.locator(".ad-authoring-view-tabs")).toBeVisible();
      await expect(designerPanel).toBeHidden();
      const inputsPanel = centerContent.getByRole("tabpanel", { name: "Inputs" });
      await expect(inputsPanel).toBeVisible();
      await expect(diagnostics).toBeVisible();
      await inputsPanel.getByRole("button", { name: "Add input", exact: true }).click();
      await inputsPanel.getByRole("textbox", { name: "Input name" }).fill("Greeting");
      await inputsPanel.getByRole("button", { name: "Add input", exact: true }).last().click();
      const greetingRow = inputsPanel.locator("tr[data-contract-row-kind='input'][data-contract-reference-key='greeting']");
      const greetingDetails = inputsPanel.locator(".ad-contract-workbench-member[data-contract-kind='input'][data-contract-index='0']");
      const greetingName = greetingDetails.locator("input[data-contract-field='name']");
      await expect(greetingName).toHaveValue("Greeting");
      await greetingName.fill("Greeting input");
      await greetingName.press("Enter");
      await expect(greetingName).toHaveValue("Greeting input");
      await expect(greetingDetails.getByRole("checkbox", { name: "Greeting input required" })).toBeVisible();
      const greetingToggle = greetingRow.locator(".ad-contract-details-toggle");
      if (await greetingToggle.getAttribute("aria-expanded") !== "true") await greetingToggle.click();
      await expect(greetingDetails).toBeVisible();
      const greetingDetailRow = greetingDetails.locator("xpath=ancestor::tr[contains(@class, 'ad-contract-detail-row')]");
      await expect(centerView).toHaveCSS("overflow-y", "auto");
      await expect(inputsPanel).toHaveCSS("padding-left", "20px");
      const inputRows = await Promise.all([greetingRow.boundingBox(), greetingDetailRow.boundingBox()]);
      expect(inputRows[0]).not.toBeNull();
      expect(inputRows[1]).not.toBeNull();
      expect(inputRows[1]!.y).toBeGreaterThanOrEqual(inputRows[0]!.y + inputRows[0]!.height);
      expect(Math.abs(inputRows[1]!.x - inputRows[0]!.x)).toBeLessThanOrEqual(1);
      expect(Math.abs(inputRows[1]!.width - inputRows[0]!.width)).toBeLessThanOrEqual(1);
      await inputsPanel.evaluate(element => {
        const scrollProbe = document.createElement("div");
        scrollProbe.setAttribute("data-test-scroll-probe", "");
        scrollProbe.setAttribute("aria-hidden", "true");
        scrollProbe.style.height = "1200px";
        element.append(scrollProbe);
      });
      const centerScroll = await centerView.evaluate(element => ({ scrollHeight: element.scrollHeight, clientHeight: element.clientHeight }));
      expect(centerScroll.scrollHeight).toBeGreaterThan(centerScroll.clientHeight);
      await centerView.evaluate(element => { element.scrollTop = element.scrollHeight; });
      expect(await centerView.evaluate(element => element.scrollTop)).toBeGreaterThan(0);
      await inputsPanel.evaluate(element => element.querySelector("[data-test-scroll-probe]")?.remove());
      await centerView.evaluate(element => { element.scrollTop = 0; });
      await expect(palette).toHaveAttribute("data-view-switch-sentinel", "mounted");
      await expect(palette).toBeHidden();
      await expect(inspector).toBeHidden();
      if (width > 600) await expect(paletteSearch).toHaveValue("Sequence");
      await expect(inspector).toHaveAttribute("data-view-switch-sentinel", "mounted");
      expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
      await page.screenshot({ path: testInfo.outputPath(`graph-inputs-${theme}-${width}.png`) });

      await inputsTab.focus();
      for (const [tabName, panelName] of [["Outputs", "Outputs"], ["Outcomes", "Outcomes"], ["Variables", "Variables"]] as const) {
        const tab = authoringViews.getByRole("tab", { name: new RegExp(`^${tabName}`) });
        await page.keyboard.press("ArrowRight");
        await expect(tab).toBeFocused();
        await expect(tab).toHaveAttribute("aria-selected", "true");
        const panel = centerContent.getByRole("tabpanel", { name: panelName });
        await expect(panel).toBeVisible();
        await expect(panel).toHaveCSS("padding-left", "20px");
        await expect(panel.locator(".wf-properties-section").first()).toBeVisible();
        if (tabName === "Outputs") {
          await panel.getByRole("button", { name: "Add output", exact: true }).click();
          await panel.getByRole("textbox", { name: "Output name" }).fill("Total");
          await panel.getByRole("button", { name: "Add output", exact: true }).last().click();
          const outputRow = panel.locator("tr[data-contract-row-kind='output'][data-contract-reference-key='total']");
          await expect(outputRow.locator("input[data-contract-field='name']")).toHaveValue("Total");
          const outputToggle = outputRow.locator(".ad-contract-details-toggle");
          if (await outputToggle.getAttribute("aria-expanded") !== "true") await outputToggle.click();
          const outputDetails = panel.locator(".ad-contract-workbench-member[data-contract-kind='output'][data-contract-reference-key='total']");
          await expect(outputDetails.locator(".ad-output-primary.has-value-editor")).toBeVisible();
          const outputDetailRow = outputDetails.locator("xpath=ancestor::tr[contains(@class, 'ad-contract-detail-row')]");
          const outputBounds = await Promise.all([outputRow.boundingBox(), outputDetailRow.boundingBox()]);
          expect(outputBounds[0]).not.toBeNull();
          expect(outputBounds[1]).not.toBeNull();
          expect(outputBounds[1]!.y).toBeGreaterThanOrEqual(outputBounds[0]!.y + outputBounds[0]!.height);
          const outputColumns = await panel.locator(".ad-output-primary.has-value-editor").evaluate(element => getComputedStyle(element).gridTemplateColumns.trim().split(/\s+/).length);
          expect(outputColumns).toBe(1);
          await tab.focus();
        }
        if (tabName === "Outcomes") {
          await panel.getByRole("button", { name: "Add outcome", exact: true }).click();
          await panel.getByRole("textbox", { name: "Outcome name" }).fill("Succeeded");
          await panel.getByRole("button", { name: "Add outcome", exact: true }).last().click();
          const outcomeRow = panel.locator("tr[data-contract-row-kind='outcome'][data-contract-reference-key='succeeded']");
          await expect(outcomeRow.locator("input[data-contract-field='name']")).toHaveValue("Succeeded");
          const emitted = outcomeRow.getByRole("checkbox", { name: "Succeeded emitted" });
          await expect(emitted).toBeVisible();
          await emitted.check();
          await expect(emitted).toBeChecked();
          const outcomeToggle = outcomeRow.locator(".ad-contract-details-toggle");
          if (await outcomeToggle.getAttribute("aria-expanded") !== "true") await outcomeToggle.click();
          await expect(panel.locator(".ad-contract-workbench-member[data-contract-kind='outcome'][data-contract-reference-key='succeeded']")).toBeVisible();
          await tab.focus();
        }
        await expect(palette).toHaveAttribute("data-view-switch-sentinel", "mounted");
        await expect(inspector).toHaveAttribute("data-view-switch-sentinel", "mounted");
        await page.screenshot({ path: testInfo.outputPath(`graph-${tabName.toLowerCase()}-${theme}-${width}.png`) });
      }

      for (const tabName of ["Outcomes", "Outputs", "Inputs", "Designer"] as const) {
        const tab = authoringViews.getByRole("tab", { name: new RegExp(`^${tabName}`) });
        await page.keyboard.press("ArrowLeft");
        await expect(tab).toBeFocused();
        await expect(tab).toHaveAttribute("aria-selected", "true");
      }
      await expect(designerPanel).toBeVisible();
      await expect(palette).toHaveAttribute("data-view-switch-sentinel", "mounted");
      if (width > 600) await expect(paletteSearch).toHaveValue("Sequence");
      await expect(inspector).toHaveAttribute("data-view-switch-sentinel", "mounted");
      await expect(canvasTabs.locator(".ad-authoring-view-tabs")).toBeVisible();

      await editor.evaluate(element => { element.scrollTop = 0; });
      await openMoreActions(page);
      const advanced = page.locator(".ad-authoring-advanced");
      await advanced.locator(":scope > summary").evaluate(element => (element as HTMLElement).click());
      await advanced.getByRole("button", { name: "Edit code", exact: true }).evaluate(element => (element as HTMLButtonElement).click());
      const codeTab = authoringViews.getByRole("tab", { name: "Code", exact: true });
      await expect(codeTab).toHaveAttribute("aria-selected", "true");
      const codePanel = centerContent.getByRole("tabpanel", { name: "Code" });
      await expect(codePanel).toBeVisible();
      await expect(codePanel.locator(".ad-code-view")).toBeVisible();
      await expect(codePanel.locator(".ad-code-view")).toHaveCSS("min-height", "0px");
      await expect(palette).toHaveAttribute("data-view-switch-sentinel", "mounted");
      await expect(inspector).toHaveAttribute("data-view-switch-sentinel", "mounted");
      expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
      await page.screenshot({ path: testInfo.outputPath(`graph-code-${theme}-${width}.png`) });
    });
  }
}

for (const width of [1440, 390]) {
  test(`Activity Definition workspace toolbar matches Workflow Definition styling at ${width}px`, async ({ page }, testInfo) => {
    const state = await mockActivityDefinitionAuthoring(page);
    await mockEditorEntry(page, state);
    await page.setViewportSize({ width, height: 900 });
    await page.goto(`/?mode=activity-definitions&definition=activity-def-browser&section=editor&draft=activity-draft-browser&theme=dark`);

    const editorShell = page.locator("main.ad-draft-editor.wf-editor");
    const activityTitle = page.locator(".wf-editor-title > strong");
    const activityStatus = page.locator(".ad-draft-context .wf-editor-save-status");
    const activitySave = page.getByRole("button", { name: "Save", exact: true });
    const activityPublish = page.locator(".studio-split-button-primary");
    const activityRun = page.getByRole("button", { name: "Test Run", exact: true });
    const activityMore = page.getByRole("button", { name: "More activity actions", exact: true });
    await expect(page.getByLabel("Activity Graph designer")).toBeVisible();
    await expect(editorShell).toBeVisible();
    await expect(activityTitle).toHaveText("Browser graph activity");
    await expect(activityStatus).toHaveText("Saved");
    await expect(activityStatus.locator("svg.lucide-check")).toBeVisible();
    await expect(page.locator(".ad-draft-context")).not.toContainText("Unpublished changes");
    await expect(activitySave).toBeVisible();
    await expect(activityPublish).toBeVisible();
    await expect(activityRun).toBeVisible();
    const publishOptions = page.getByRole("button", { name: "Publish options", exact: true });
    await publishOptions.focus();
    await page.keyboard.press("ArrowDown");
    const publishMenu = page.getByRole("menu", { name: "Publish action" });
    await expect(publishMenu).toBeVisible();
    await expect(publishMenu.getByRole("menuitemradio", { name: "Review & publish", exact: true })).toBeFocused();
    await page.keyboard.press("End");
    await expect(publishMenu.getByRole("menuitemradio", { name: "Publish", exact: true })).toBeFocused();
    await page.keyboard.press("Escape");
    await expect(publishMenu).toHaveCount(0);
    await expect(publishOptions).toBeFocused();
    await page.screenshot({ path: testInfo.outputPath("activity-publication-split.png"), fullPage: true });
    await activityMore.click();
    await expect(page.locator(".ad-authoring-history > summary")).toBeVisible();
    await expect(page.locator(".ad-authoring-advanced > summary")).toBeVisible();
    await page.keyboard.press("Escape");
    await expect(activityMore).toBeFocused();
    const statusAndCanvas = await page.evaluate(() => {
      const status = document.querySelector(".ad-draft-context .wf-editor-save-status")!.getBoundingClientRect();
      const canvasTools = document.querySelector(".ad-authoring-toolbar-actions .wf-canvas-tools")!.getBoundingClientRect();
      return { statusRight: status.right, statusBottom: status.bottom, canvasLeft: canvasTools.left, canvasTop: canvasTools.top };
    });
    if (width > 600) {
      expect(statusAndCanvas.canvasLeft - statusAndCanvas.statusRight).toBeGreaterThanOrEqual(0);
      expect(statusAndCanvas.canvasLeft - statusAndCanvas.statusRight).toBeLessThanOrEqual(24);
    } else {
      expect(statusAndCanvas.statusBottom).toBeLessThanOrEqual(statusAndCanvas.canvasTop + 1);
    }

    const toolbarStyles = () => page.getByRole("button", { name: "Test Run", exact: true }).evaluate(run => {
      const readStyle = (element: Element, includeColor: boolean) => {
        const style = getComputedStyle(element);
        return [style.height, style.borderColor, style.backgroundColor, ...(includeColor ? [style.color] : []), style.fontWeight];
      };
      const shell = run.closest("main.wf-editor")!;
      const title = shell.querySelector(".wf-editor-title > strong")!;
      const save = shell.querySelector(".wf-save-button")!;
      const publish = shell.querySelector(".studio-split-button-primary")!;
      const trigger = shell.querySelector(".studio-split-button-trigger")!;
      return {
        title: [getComputedStyle(title).fontSize, getComputedStyle(title).fontWeight, getComputedStyle(title).lineHeight],
        shellPadding: [getComputedStyle(shell).paddingLeft, getComputedStyle(shell).paddingRight],
        controlRadius: getComputedStyle(shell).getPropertyValue("--wf-radius").trim(),
        controlRadii: [getComputedStyle(save).borderRadius, getComputedStyle(run).borderRadius],
        save: readStyle(save, false),
        publish: readStyle(publish, true),
        publishRadii: [
          getComputedStyle(publish).borderRadius,
          getComputedStyle(trigger).borderRadius
        ],
        run: readStyle(run, true)
      };
    });
    // A color reads in another notation while its transition runs, even when it does not change.
    const expectSettled = () => expect.poll(() => page.evaluate(() =>
      document.getAnimations().filter(animation => animation instanceof CSSTransition).length)).toBe(0);
    const comparable = async () => {
      const { controlRadius: _radius, controlRadii: _radii, ...styles } = await toolbarStyles();
      return styles;
    };
    await expectSettled();
    const activityStyles = await toolbarStyles();
    if (width > 600) {
      const centres = await Promise.all([activitySave, activityPublish, activityRun].map(async button => {
        const box = (await button.boundingBox())!;
        return box.y + box.height / 2;
      }));
      expect(Math.max(...centres) - Math.min(...centres)).toBeLessThanOrEqual(1);
    }

    await page.goto(`/?mode=workflow-toolbar&theme=dark&app-styles=1&name=Browser%20graph%20activity`);
    const workflowTitle = page.locator(".wf-editor-title > strong");
    await expect(workflowTitle).toHaveText("Browser graph activity");
    const { controlRadius: workflowControlRadius, controlRadii: workflowControlRadii } = await toolbarStyles();
    const { controlRadius: activityControlRadius, controlRadii: activityControlRadii, ...activityComparableStyles } = activityStyles;
    expect(activityControlRadii).toEqual([activityControlRadius, activityControlRadius]);
    expect(workflowControlRadii).toEqual([workflowControlRadius, workflowControlRadius]);
    await expect.poll(comparable).toEqual(activityComparableStyles);
  });
}

test("Activity Definition Save keeps its border and disabled style without the graph editor", async ({ page }) => {
  await mockActivityDefinitions(page);
  await page.goto("/?mode=activity-definitions&definition=definition-1&section=editor&draft=draft-1");
  const save = page.getByRole("button", { name: "Save", exact: true });
  await expect(save).toBeDisabled();
  await expect(page.locator("main.ad-draft-editor")).not.toHaveClass(/is-graph-designer/);
  await expect(save).toHaveCSS("border-top-width", "1px");
  await expect(save).toHaveCSS("border-top-style", "solid");
  // The workflow editor toolbar uses the same opacity for disabled buttons.
  await expect(save).toHaveCSS("opacity", "0.75");
});

test("Activity Definition recovers a failed provider editor asset on the same saved draft", async ({ page }) => {
  const state = await mockActivityDefinitionAuthoring(page);
  await mockEditorEntry(page, state);
  let failEditorModule = true;
  let editorModuleRequests = 0;
  await page.route(/ActivityGraphImplementationEditor\.tsx/, async route => {
    editorModuleRequests++;
    if (failEditorModule) return route.abort();
    return route.continue();
  });

  await page.goto("/?mode=activity-definitions&definition=activity-def-browser&section=editor&draft=activity-draft-browser");
  const editorFailure = page.locator(".ad-designer-view [role='alert']");
  await expect(editorFailure).toContainText("Implementation editor unavailable");
  await expect(editorFailure).toContainText("Studio assets");
  await expect.poll(() => editorModuleRequests).toBeGreaterThan(0);
  await expect(page.getByRole("button", { name: "Reload draft", exact: true })).toBeVisible();
  await page.getByRole("tablist", { name: "Activity Definition authoring views" }).getByRole("tab", { name: /^Inputs/ }).click();
  await expect(page.getByRole("tab", { name: /^Inputs/ })).toHaveAttribute("aria-selected", "true");
  await expect(page.getByRole("heading", { name: "Browser graph activity" })).toBeVisible();
  expect(new URL(page.url()).searchParams.get("draft")).toBe("activity-draft-browser");

  await page.getByRole("tablist", { name: "Activity Definition authoring views" }).getByRole("tab", { name: "Designer", exact: true }).click();
  failEditorModule = false;
  await page.getByRole("button", { name: "Reload draft", exact: true }).click();
  // The button reloads the whole page, including the editor module.
  await expect(page.getByLabel("Activity Graph designer")).toBeVisible({ timeout: 15_000 });
  await expect(page).toHaveURL(/draft=activity-draft-browser/);
  expect(state.draftCreationRequests).toHaveLength(0);
});

test("Activity editor starts a draft only on the first change and keeps that change after reload", async ({ page }, testInfo) => {
  const state = await mockActivityDefinitionAuthoring(page);
  state.draft.status = "published";
  state.headVersionId = "published-version";
  state.recommendedVersionId = "published-version";
  state.publishedVersions.push({ versionId: "published-version", version: "1.0.0", draft: structuredClone(state.draft) });
  await mockEditorEntry(page, state);
  await page.goto("/?mode=activity-definitions&definition=activity-def-browser&theme=light");
  await expect(page.getByLabel("Activity Graph designer")).toBeVisible();
  expect(state.draftCreationRequests).toHaveLength(0);
  await page.screenshot({ path: testInfo.outputPath("published-editor.png") });
  await page.getByRole("tablist", { name: "Activity Definition authoring views" }).getByRole("tab", { name: /^Inputs/ }).click();
  await page.getByRole("button", { name: "Add input", exact: true }).click();
  await page.getByRole("textbox", { name: "Input name", exact: true }).fill("Customer note");
  await page.getByRole("button", { name: "Add input", exact: true }).last().click();
  await expectSavedRevision(page, 2);
  expect(state.draftCreationRequests).toEqual([{ sourceVersionId: "published-version", presentationLabel: null }]);
  await expect(page).toHaveURL(/draft=activity-draft-browser-follow-up/);
  await page.reload();
  await page.getByRole("tablist", { name: "Activity Definition authoring views" }).getByRole("tab", { name: /^Inputs/ }).click();
  const input = page.getByRole("row", { name: /Customer note/ });
  await expect(input).toBeVisible();
  await input.getByRole("button", { name: "Edit input Customer note", exact: true }).click();
  await expect(page.getByRole("textbox", { name: "Name", exact: true })).toHaveValue("Customer note");
  expect(state.draftCreationRequests).toHaveLength(1);
  await page.screenshot({ path: testInfo.outputPath("first-change-persisted.png") });
});

for (const includePublishedResult of [true, false]) {
  const testName = includePublishedResult
    ? "runs the exact published version without creating a draft"
    : "reports a completed published receipt without a result as unavailable";

  test(`Activity Definition Test Run ${testName}`, async ({ page }, testInfo) => {
    const state = await mockActivityDefinitionAuthoring(page);
    await createBrowserActivity(page);
    state.draft.status = "published";
    state.draft.contract.outputs.push({
      referenceKey: "greeting",
      name: "Greeting",
      type: { alias: "String", collectionKind: "Single" },
      storageDriverKey: "elsa.json",
      isNullable: false
    });
    state.draft.contract.outcomes.push({ referenceKey: "greeted", name: "Greeted", isEmitted: true, description: null });
    state.draftsById.set(state.draft.draftId, state.draft);
    state.headVersionId = "published-version-newer";
    state.recommendedVersionId = "published-version-newer";
    state.testRunStatuses = ["Completed"];
    state.testRunIncludePublishedResult = includePublishedResult;
    state.publishedVersions.push(
      { versionId: "published-version-exact", version: "1.2.3", draft: structuredClone(state.draft) },
      { versionId: "published-version-newer", version: "3.4.5", draft: structuredClone(state.draft) }
    );
    await mockEditorEntry(page, state);
    await page.goto("/?mode=activity-definitions&definition=activity-def-browser&section=editor&version=published-version-exact");

    const runButton = page.getByRole("button", { name: "Test Run", exact: true });
    await expect(runButton).toBeEnabled();
    expect(state.draftCreationRequests).toHaveLength(0);
    await runButton.click();
    const dialog = page.getByRole("dialog", { name: "Test run: Browser graph activity" });
    await expect(dialog.getByText("Runs published version 1.2.3. It does not use or change any draft.")).toBeVisible();
    const startResponse = page.waitForResponse(response => response.request().method() === "POST"
      && new URL(response.url()).pathname === "/publishing/activity-versions/published-version-exact/test-runs");
    await dialog.getByRole("button", { name: "Run test", exact: true }).click();
    const start = await (await startResponse).json();
    await expect(dialog.getByText("Completed", { exact: true })).toBeVisible();
    const result = dialog.getByRole("status", { name: "Result status" });
    const outcome = dialog.getByLabel("Outcome", { exact: true });
    const outputs = dialog.getByRole("list", { name: "Outputs", exact: true });
    if (includePublishedResult) {
      expect(start.resultStatus).toBe("Pending");
      await expect(result).toContainText("Available");
      await expect(outcome).toContainText("Greeted");
      await expect(dialog.getByRole("heading", { name: "Committed outputs" })).toBeVisible();
      await expect(outputs.getByRole("listitem")).toHaveCount(1);
      await expect(outputs.getByRole("listitem")).toContainText("Greeting");
      await expect(outputs.getByRole("listitem")).toContainText("Hello from the committed result!");
    } else {
      expect(start).not.toHaveProperty("resultStatus");
      await expect(result).toContainText("Unavailable");
      await expect(dialog.getByText("The committed result could not be read.")).toBeVisible();
      await expect(outcome).toHaveCount(0);
      await expect(outputs).toHaveCount(0);
    }
    await expect(dialog.getByText("Hello, Ada!", { exact: true })).toHaveCount(0);
    expect(state.testRunSourceVersionId).toBe("published-version-exact");
    expect(state.draftCreationRequests).toHaveLength(0);
    expect(state.testRunWrites).toBe(1);
    expect(state.testRunStatusReads).toBeGreaterThan(0);
    await dialog.screenshot({ path: testInfo.outputPath(includePublishedResult ? "published-result-available.png" : "published-result-unavailable.png") });
  });
}

for (const missingRelation of ["activity-version-test-run-dispatch", "activity-version-test-run-idempotency-status"] as const) {
  test(`Activity Definition Test Run explains missing ${missingRelation} before asking for inputs`, async ({ page }) => {
    const state = await mockActivityDefinitionAuthoring(page);
    await createBrowserActivity(page);
    state.draft.status = "published";
    state.draftsById.set(state.draft.draftId, state.draft);
    state.headVersionId = "published-version-exact";
    state.recommendedVersionId = "published-version-exact";
    state.publishedVersions.push({ versionId: "published-version-exact", version: "1.2.3", draft: structuredClone(state.draft) });
    await page.route("**/capabilities", async route => {
      const body = authoringApiCapabilities();
      const publishing = body.capabilities.find(capability => capability.id === "elsa.api.publishing")!;
      publishing.links = publishing.links.filter(link => link.rel !== missingRelation);
      await route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(body) });
    });
    await mockEditorEntry(page, state);
    await page.goto("/?mode=activity-definitions&definition=activity-def-browser&section=editor&version=published-version-exact");
    const dialog = page.getByRole("dialog", { name: "Test run: Browser graph activity" });
    await page.getByRole("button", { name: "Test Run", exact: true }).click();
    await expect(dialog.getByText("This server does not advertise published Test Run dispatch and receipt lookup. Restart Workbench with the current Foundation build, then reload Studio. No inputs were entered and no Runtime execution was started.")).toBeVisible();
    await expect(dialog.getByRole("heading", { name: "Inputs" })).toHaveCount(0);
    await expect(dialog.getByRole("button", { name: "Run test" })).toHaveCount(0);
    expect(state.testRunWrites).toBe(0);
    expect(state.draftCreationRequests).toHaveLength(0);
  });
}

test("Activity editor previews published block changes without a draft and creates one on Apply", async ({ page }, testInfo) => {
  const state = await mockActivityDefinitionAuthoring(page);
  await createBrowserActivity(page);
  state.validationMode = "valid";
  state.draft.layout = [{ nodeId: "root", data: { position: { x: 37, y: 61 } } }];
  state.draft.status = "published";
  state.headVersionId = "published-version-newer";
  state.recommendedVersionId = "published-version-newer";
  state.publishedVersions.push(
    { versionId: "published-version", version: "1.0.0", draft: structuredClone(state.draft) },
    { versionId: "published-version-newer", version: "2.0.0", draft: { ...structuredClone(state.draft), layout: [{ nodeId: "root", data: { position: { x: 300, y: 400 } } }] } }
  );
  await mockEditorEntry(page, state);
  await page.goto("/?mode=activity-definitions&definition=activity-def-browser&section=editor&version=published-version&theme=dark");
  await expect(page.getByLabel("Activity Graph designer")).toBeVisible();
  const commands = page.getByRole("group", { name: "Named block commands", exact: true });
  const blocksMenu = commands.getByRole("button", { name: "Blocks", exact: true });
  const createSequence = page.getByRole("button", { name: "Create Sequence block", exact: true }).or(page.getByRole("menuitem", { name: "Create Sequence block", exact: true }));
  if (await blocksMenu.isVisible()) await blocksMenu.click();
  await expect(createSequence).toBeEnabled();
  expect(state.draftCreationRequests).toHaveLength(0);
  await page.screenshot({ path: testInfo.outputPath("published-block-editing.png") });
  await createSequence.click();
  const dialog = page.getByRole("dialog", { name: "Create Sequence block", exact: true });
  await dialog.getByRole("textbox", { name: "Name", exact: true }).fill("Audited steps");
  await dialog.getByRole("button", { name: "Preview change", exact: true }).click();
  await expect(dialog.getByText(/complete resource passed its normal validation/i)).toBeVisible();
  expect(state.candidateValidationRequests).toContainEqual(expect.objectContaining({ versionId: "published-version" }));
  expect(state.draftCreationRequests).toHaveLength(0);
  await dialog.getByRole("button", { name: "Apply change", exact: true }).click();
  await expect(page.locator(".wf-sequence-step").getByText("Audited steps", { exact: true })).toBeVisible();
  await expect(page).toHaveURL(/draft=activity-draft-browser-follow-up/);
  expect(state.draftCreationRequests).toEqual([{ sourceVersionId: "published-version", presentationLabel: null }]);
  await expectSavedRevision(page, 2);
  expect(state.draft.layout).toContainEqual({ nodeId: "root", data: { position: { x: 37, y: 61 } } });
  expect(state.candidateValidationRequests.at(-1)).toMatchObject({ versionId: "published-version" });
});

async function mockEditorEntry(page: Page, state: Awaited<ReturnType<typeof mockActivityDefinitionAuthoring>>) {
  await page.route(/\/design\/activities\/definitions\?.*/, route => route.fulfill({ json: pageOf([authoringManagementDefinition(state)]) }));
  await page.route(/\/design\/activities\/definitions\/activity-def-browser\/drafts\?.*/, route => route.fulfill({ json: pageOf([...state.draftsById.values()].map(item => ({
    draft: { ...authoringDraftSummary(item), status: item.status }, actions: [{ action: "edit-draft", allowed: true }]
  }))) }));
}

for (const theme of ["light", "dark"]) {
  for (const viewport of [
    { width: 1440, long: false, description: true },
    { width: 1440, long: false, description: false },
    { width: 360, long: true, description: true }
  ]) {
    test(`Activity Definition header stays compact and aligned (${theme}, ${viewport.width}, description=${viewport.description})`, async ({ page }, testInfo) => {
      await mockActivityDefinitions(page);
      const detail = definition();
      if (viewport.long) detail.definition.displayName = "Invoice processing rules for international accounts and regional policy groups";
      if (!viewport.description) detail.definition.description = "";
      await page.route("**/design/activities/definitions/definition-1", route => route.fulfill({ json: detail }));
      await page.route(/\/design\/activities\/definitions\/definition-1\/drafts\?.*/, route => route.fulfill({
        json: pageOf([{ ...draft(), actions: [{ action: "edit-draft", allowed: true }] }])
      }));
      await page.setViewportSize({ width: viewport.width, height: 900 });
      await page.goto(`/?mode=activity-definitions&definition=definition-1&section=overview&theme=${theme}`);
      const header = page.locator(".ad-workbench .studio-page-header");
      await expect(header.getByRole("heading", { name: detail.definition.displayName })).toBeVisible();
      await expect(header.getByRole("button", { name: "Edit", exact: true })).toBeEnabled();
      await expect(header.locator(".ad-kicker")).toHaveCount(0);
      const geometry = await page.evaluate(() => {
        const bounds = (selector: string) => document.querySelector(selector)!.getBoundingClientRect();
        const header = bounds(".ad-workbench .studio-page-header"), heading = bounds("#activity-definition-title"),
          actions = bounds(".ad-workbench .studio-page-actions"), tabs = bounds('.ad-workbench [role="tablist"]');
        return { height: header.height, gap: tabs.top - header.bottom, titleCenter: heading.top + heading.height / 2,
          actionCenter: actions.top + actions.height / 2, actionsTop: actions.top, headingBottom: heading.bottom,
          overflow: document.documentElement.scrollWidth - document.documentElement.clientWidth };
      });
      expect(geometry.overflow).toBeLessThanOrEqual(0);
      expect(geometry.gap).toBeGreaterThanOrEqual(0);
      expect(geometry.gap).toBeLessThanOrEqual(8);
      if (viewport.width > 760) {
        expect(geometry.height).toBeLessThan(120);
        expect(Math.abs(geometry.titleCenter - geometry.actionCenter)).toBeLessThanOrEqual(8);
      } else {
        expect(geometry.actionsTop).toBeGreaterThan(geometry.headingBottom);
      }
      await page.screenshot({ path: testInfo.outputPath(`header-${theme}-${viewport.width}.png`) });
      await page.getByText("Advanced", { exact: true }).click();
      await expect(page.getByText("Finance", { exact: true })).toBeVisible();
      const back = page.getByRole("link", { name: "Activity definitions", exact: true });
      await back.focus();
      await back.press("Enter");
      await expect(page.getByRole("heading", { name: "Activity definitions", exact: true })).toBeVisible();
    });
  }

  test(`Activity Definition header preserves source-owned read-only controls (${theme})`, async ({ page }) => {
    await mockActivityDraftManagement(page, { sourceOwned: true });
    await page.goto(`/?mode=activity-definitions&definition=definition-1&section=overview&theme=${theme}`);
    const header = page.locator(".ad-workbench .studio-page-header");
    await expect(header.getByRole("button", { name: /^Refresh(?: activity definitions?)?$/i })).toBeEnabled();
    await expect(header.locator(".ad-primary-action")).toHaveCount(0);
    await expect(page.getByText("Provided by an installed module. Read-only in Studio.")).toBeVisible();
  });
}

for (const theme of ["light", "dark"]) {
  test(`Activity Definitions search shows its empty focused insertion marker (${theme})`, async ({ page }, testInfo) => {
    await mockActivityDefinitions(page);
    await page.setViewportSize({ width: 1280, height: 800 });
    await page.goto(`/?mode=activity-definitions&theme=${theme}`);

    const input = page.getByRole("searchbox", { name: "Search" });
    const shell = input.locator("..");
    await input.focus();
    await expect(input).toBeFocused();
    await expect(input).toHaveAttribute("placeholder", "Name, type key, or category");

    const focusedEmpty = await input.evaluate(element => {
      const style = getComputedStyle(element);
      const rootStyle = getComputedStyle(document.documentElement);
      const marker = getComputedStyle(element.parentElement!, "::after");
      return {
        fontSize: Number.parseFloat(style.fontSize),
        expectedFontSize: Number.parseFloat(rootStyle.getPropertyValue("--studio-body-size")),
        markerOpacity: marker.opacity,
        markerWidth: Number.parseFloat(marker.width),
        markerLeft: Number.parseFloat(marker.left),
        shellLeft: element.parentElement!.getBoundingClientRect().left,
        shellBorderLeft: Number.parseFloat(getComputedStyle(element.parentElement!).borderLeftWidth),
        inputLeft: element.getBoundingClientRect().left,
        outlineStyle: getComputedStyle(element.parentElement!).outlineStyle,
        outlineWidth: getComputedStyle(element.parentElement!).outlineWidth
      };
    });
    expect(focusedEmpty.fontSize).toBeGreaterThanOrEqual(focusedEmpty.expectedFontSize - 0.1);
    expect(focusedEmpty.markerOpacity).toBe("1");
    expect(focusedEmpty.markerWidth).toBeGreaterThanOrEqual(2);
    expect(Math.abs(focusedEmpty.shellLeft + focusedEmpty.shellBorderLeft + focusedEmpty.markerLeft - focusedEmpty.inputLeft))
      .toBeLessThanOrEqual(1);
    expect(focusedEmpty.outlineStyle).toBe("solid");
    expect(focusedEmpty.outlineWidth).toBe("2px");
    await testInfo.attach(`activity-definitions-search-${theme}.png`, {
      body: await page.screenshot({ caret: "initial" }),
      contentType: "image/png"
    });

    await shell.evaluate(element => element.setAttribute("dir", "rtl"));
    const rtlMarker = await input.evaluate(element => {
      const shell = element.parentElement!;
      const shellStyle = getComputedStyle(shell);
      const marker = getComputedStyle(shell, "::after");
      return {
        opacity: marker.opacity,
        right: Number.parseFloat(marker.right),
        shellRight: shell.getBoundingClientRect().right,
        shellBorderRight: Number.parseFloat(shellStyle.borderRightWidth),
        inputRight: element.getBoundingClientRect().right
      };
    });
    expect(rtlMarker.opacity).toBe("1");
    expect(Math.abs(rtlMarker.shellRight - rtlMarker.shellBorderRight - rtlMarker.right - rtlMarker.inputRight))
      .toBeLessThanOrEqual(1);
    await shell.evaluate(element => element.removeAttribute("dir"));

    await input.fill("Invoice");
    await expect(input).toHaveValue("Invoice");
    await expect.poll(() => shell.evaluate(element => getComputedStyle(element, "::after").opacity)).toBe("0");
    await input.fill("");
    await expect(input).toHaveAttribute("placeholder", "Name, type key, or category");
    await expect.poll(() => shell.evaluate(element => getComputedStyle(element, "::after").opacity)).toBe("1");
    await input.evaluate(element => (element as HTMLInputElement).blur());
    await expect.poll(() => shell.evaluate(element => getComputedStyle(element, "::after").opacity)).toBe("0");
    await input.focus();
    await expect.poll(() => shell.evaluate(element => getComputedStyle(element, "::after").opacity)).toBe("1");

    await page.emulateMedia({ forcedColors: "active" });
    const forcedColors = await shell.evaluate(element => ({
      active: matchMedia("(forced-colors: active)").matches,
      markerColor: getComputedStyle(element, "::after").backgroundColor
    }));
    expect(forcedColors.active).toBe(true);
    expect(forcedColors.markerColor).not.toBe("rgba(0, 0, 0, 0)");
  });
}

test("Activity Definitions supports keyboard navigation from the editor into history and exact draft URLs", async ({ page }) => {
  await mockActivityDefinitions(page);
  await page.goto("/?mode=activity-definitions");

  const row = page.getByRole("row", { name: "Open Activity Definition Invoice evaluator" });
  await expect(row).toBeVisible();
  await row.focus();
  await page.keyboard.press("Enter");

  await expect(page.getByRole("heading", { name: "Invoice evaluator" })).toBeVisible();
  await openEditorDetails(page);
  await openAdvancedDetails(page);
  await expect(page.getByText("Finance", { exact: true })).toBeVisible();
  await expect(page.getByText("Contoso.InvoiceEvaluator")).toBeVisible();
  const overview = page.getByRole("tab", { name: "Overview" });
  await overview.focus();
  await page.keyboard.press("ArrowRight");
  await expect(page.getByRole("tab", { name: "Drafts" })).toHaveAttribute("aria-selected", "true");
  await page.getByRole("button").filter({ hasText: "Revision 3" }).click();
  await expect(page).toHaveURL(/definition=definition-1.*section=drafts.*draft=draft-1/);
});

test("Activity Definition row actions stay isolated and open version history", async ({ page }) => {
  const archiveable = { ...definition(), actions: [{ action: "archive-definition", allowed: true }] };
  await mockActivityDefinitions(page, route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify(pageOf([archiveable]))
  }));
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto("/?mode=activity-definitions");

  const row = page.getByRole("row", { name: "Open Activity Definition Invoice evaluator" });
  await expect(page.getByRole("columnheader", { name: "Actions", exact: true })).toBeVisible();
  const trigger = row.getByRole("button", { name: "Actions for Invoice evaluator" });
  const triggerBounds = (await trigger.boundingBox())!;
  const actionsBounds = (await row.locator('[data-label="Actions"]').boundingBox())!;
  expect(Math.abs(triggerBounds.x + triggerBounds.width - actionsBounds.x - actionsBounds.width)).toBeLessThanOrEqual(1);

  await trigger.click();
  const menu = page.getByRole("menu");
  await expect(menu.getByRole("menuitem")).toHaveText(["Edit", "Publish", "Archive", "Version history", "Usage"]);
  await expect(page).not.toHaveURL(/definition=/);
  await menu.getByRole("menuitem", { name: "Version history", exact: true }).click();

  await expect(page).toHaveURL(/definition=definition-1.*section=versions/);
  await expect(page.getByRole("tab", { name: "Versions", exact: true })).toHaveAttribute("aria-selected", "true");
});

test("Activity Definition archive uses confirmation and removes only the collection entry", async ({ page }) => {
  let archived = false;
  let archiveRequests = 0;
  const archiveable = { ...definition(), actions: [{ action: "archive-definition", allowed: true }] };
  await mockActivityDefinitions(page, route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify(pageOf(archived ? [] : [archiveable]))
  }));
  await page.route("**/design/activities/definitions/definition-1", async route => {
    if (route.request().method() === "DELETE") {
      archiveRequests++;
      archived = true;
      await route.fulfill({ status: 204 });
      return;
    }
    await route.fallback();
  });
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto("/?mode=activity-definitions");

  const row = page.getByRole("row", { name: "Open Activity Definition Invoice evaluator" });
  const trigger = row.getByRole("button", { name: "Actions for Invoice evaluator" });
  await trigger.click();
  await page.getByRole("menuitem", { name: "Archive", exact: true }).click();
  let confirmation = page.getByRole("dialog");
  await expect(confirmation).toContainText("workflow references will remain intact");
  await confirmation.getByRole("button", { name: "Cancel", exact: true }).click();
  await expect(row).toBeVisible();
  expect(archiveRequests).toBe(0);

  await trigger.click();
  await page.getByRole("menuitem", { name: "Archive", exact: true }).click();
  confirmation = page.getByRole("dialog");
  await confirmation.getByRole("button", { name: "Archive", exact: true }).click();

  await expect(row).toHaveCount(0);
  await expect(page.getByText("No designed activities yet", { exact: true })).toBeVisible();
  expect(archiveRequests).toBe(1);
});

test("Activity Definition restore moves an archived entry back to the designed collection", async ({ page }) => {
  let restored = false;
  let restoreRequests = 0;
  const archived = { ...definition(), actions: [{ action: "restore-definition", allowed: true }] };
  await mockActivityDefinitions(page, route => {
    const archivedOnly = new URL(route.request().url()).searchParams.get("archivedOnly") === "true";
    return route.fulfill({ json: pageOf(archivedOnly && !restored ? [archived] : []) });
  });
  await page.route("**/design/activities/definitions/definition-1/restore", async route => {
    if (route.request().method() !== "POST") return route.fallback();
    restoreRequests++;
    expect(route.request().postData()).toBeNull();
    restored = true;
    await route.fulfill({ status: 204 });
  });
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto("/?mode=activity-definitions");
  await page.getByRole("button", { name: "Archived", exact: true }).click();

  const row = page.getByRole("row", { name: "Open Activity Definition Invoice evaluator" });
  await expect(row).toBeVisible();
  await row.getByRole("button", { name: "Actions for Invoice evaluator" }).click();
  const menu = page.getByRole("menu");
  await expect(menu.getByRole("menuitem")).toHaveText(["Restore", "Version history", "Usage"]);
  await menu.getByRole("menuitem", { name: "Restore", exact: true }).click();

  await expect(row).toHaveCount(0);
  await expect(page.getByText("No archived Activity Definitions", { exact: true })).toBeVisible();
  expect(restoreRequests).toBe(1);
});

test("Activity Definitions stays usable without viewport overflow at 360, 768, and 1280 pixels", async ({ page }) => {
  await mockActivityDefinitions(page);
  for (const width of [360, 768, 1280]) {
    await page.setViewportSize({ width, height: 900 });
    await page.goto("/?mode=activity-definitions");
    await expect(page.getByRole("heading", { name: "Activity Definitions" })).toBeVisible();
    await expect(page.getByRole("button", { name: "Refresh activity definitions", exact: true })).toBeVisible();
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
    expect(overflow).toBeLessThanOrEqual(0);
  }
});

test("Activity Definitions keeps provider labels readable inside the collection table", async ({ page }) => {
  const createDefinition = (definitionId: string, displayName: string, providerKey: string) => {
    const item = structuredClone(definition());
    item.definition.definitionId = definitionId;
    item.definition.displayName = displayName;
    item.lifecycle.head.providerKey = providerKey;
    item.lifecycle.recommendation.providerKey = providerKey;
    return item;
  };
  const longProviderKey = `contoso.${"activity-provider-segment.".repeat(8)}`;
  const noProviderDefinition = createDefinition("definition-no-provider", "No provider", "");
  const items = [
    createDefinition("definition-provider", "Graph activity", "elsa.activity-graph"),
    createDefinition("definition-long-provider", "Long provider", longProviderKey),
    { ...noProviderDefinition, lifecycle: { ...noProviderDefinition.lifecycle, head: null, recommendation: null } }
  ];
  await mockActivityDefinitions(page, route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify(pageOf(items))
  }));
  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto("/?mode=activity-definitions");

  const providers = page.locator(".ad-collection-provider");
  await expect(providers.nth(0)).toHaveText("elsa.activity-graph");
  await expect(providers.nth(2)).toHaveText("Not established");
  const shortProviderLines = await providers.nth(0).evaluate(element => {
    const range = document.createRange();
    range.selectNodeContents(element);
    return range.getClientRects().length;
  });
  expect(shortProviderLines).toBe(1);
  await expect(providers.nth(1)).toHaveText(longProviderKey);
  await expect(providers.nth(1)).toHaveCSS("overflow", "hidden");
  await expect(providers.nth(1)).toHaveCSS("text-overflow", "ellipsis");
  await expect(providers.nth(1)).toHaveCSS("white-space", "nowrap");
  const adjacentColumns = await providers.nth(1).evaluate(element => ({
    providerRight: element.getBoundingClientRect().right,
    identifiersLeft: element.parentElement!.querySelector('[data-label="Identifiers"]')!.getBoundingClientRect().left
  }));
  expect(adjacentColumns.providerRight).toBeLessThanOrEqual(adjacentColumns.identifiersLeft);

  await page.setViewportSize({ width: 390, height: 844 });
  const table = page.locator(".studio-table-container.ad-collection");
  const tableOverflow = await table.evaluate(element => element.scrollWidth - element.clientWidth);
  const viewportOverflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  expect(tableOverflow).toBeGreaterThan(0);
  expect(viewportOverflow).toBeLessThanOrEqual(0);
});

test("Activity Definitions restores each collection origin through real browser Back and Forward history", async ({ page }) => {
  const firstCursor = "opaque/first + cursor";
  const secondCursor = "opaque/second + cursor";
  const requests: Record<string, string>[] = [];
  await mockActivityDefinitions(page, async route => {
    const parameters = new URL(route.request().url()).searchParams;
    const request = Object.fromEntries(parameters.entries());
    requests.push(request);
    const search = parameters.get("search") ?? "";
    const continuation = !parameters.has("cursor")
      ? search === "first-origin" ? firstCursor : search === "second-origin" ? secondCursor : null
      : null;
    return route.fulfill({
      status: 200,
      contentType: "application/json",
      body: JSON.stringify({ ...collectionPage(), totalCount: 4, hasMore: continuation !== null, continuation })
    });
  });

  await page.setViewportSize({ width: 1280, height: 800 });
  await page.goto("/?mode=activity-definitions");
  const search = page.getByRole("searchbox", { name: "Search" });
  await search.fill("first-origin");
  await expect.poll(() => requests.some(request => request.search === "first-origin" && request.limit === "25")).toBe(true);
  await page.getByText("Advanced filters", { exact: true }).click();
  await page.getByLabel("Rows per page").selectOption("50");
  await expect.poll(() => requests.some(request => request.search === "first-origin" && request.limit === "50")).toBe(true);
  await page.getByRole("button", { name: /Next/ }).click();
  await expect.poll(() => requests.some(request => request.search === "first-origin" && request.cursor === firstCursor)).toBe(true);

  await page.getByRole("row", { name: "Open Activity Definition Invoice evaluator" }).click();
  await expect(page.getByRole("heading", { name: "Invoice evaluator" })).toBeVisible();
  await page.getByRole("link", { name: /^activity definitions$/i }).click();
  await expect(page.getByText("Page 2", { exact: false })).toBeVisible();
  const firstAppReturn = requests.length;
  await page.getByRole("button", { name: /^Refresh(?: activity definitions?)?$/i }).click();
  await expect.poll(() => requests.slice(firstAppReturn).some(request => request.search === "first-origin" &&
    request.limit === "50" && request.cursor === firstCursor)).toBe(true);
  await expect(page).not.toHaveURL(/cursor=/);

  await search.fill("second-origin");
  await expect.poll(() => requests.some(request => request.search === "second-origin" && request.limit === "50")).toBe(true);
  await page.getByRole("button", { name: /Next/ }).click();
  await expect.poll(() => requests.some(request => request.search === "second-origin" && request.cursor === secondCursor)).toBe(true);
  await page.getByRole("row", { name: "Open Activity Definition Invoice evaluator" }).click();
  await expect(page.getByRole("heading", { name: "Invoice evaluator" })).toBeVisible();
  await page.getByRole("link", { name: /^activity definitions$/i }).click();
  await expect(page.getByText("Page 2", { exact: false })).toBeVisible();

  let requestStart = requests.length;
  await page.goBack();
  await expect(page.getByRole("heading", { name: "Invoice evaluator" })).toBeVisible();
  await page.goBack();
  await expect(page.getByText("Page 2", { exact: false })).toBeVisible();
  await page.getByRole("button", { name: /^Refresh(?: activity definitions?)?$/i }).click();
  await expect.poll(() => requests.slice(requestStart).some(request => request.search === "second-origin" &&
    request.limit === "50" && request.cursor === secondCursor)).toBe(true);

  requestStart = requests.length;
  await page.goBack();
  await expect(page.getByRole("heading", { name: "Invoice evaluator" })).toBeVisible();
  await page.goBack();
  await expect(page.getByRole("searchbox", { name: "Search" })).toHaveValue("first-origin");
  await expect(page.getByText("Page 2", { exact: false })).toBeVisible();
  await page.getByRole("button", { name: /^Refresh(?: activity definitions?)?$/i }).click();
  await expect.poll(() => requests.slice(requestStart).some(request => request.search === "first-origin" &&
    request.limit === "50" && request.cursor === firstCursor)).toBe(true);

  requestStart = requests.length;
  await page.goForward();
  await expect(page.getByRole("heading", { name: "Invoice evaluator" })).toBeVisible();
  await page.goForward();
  await expect(page.getByRole("searchbox", { name: "Search" })).toHaveValue("second-origin");
  await expect(page.getByText("Page 2", { exact: false })).toBeVisible();
  await page.getByRole("button", { name: /^Refresh(?: activity definitions?)?$/i }).click();
  await expect.poll(() => requests.slice(requestStart).some(request => request.search === "second-origin" &&
    request.limit === "50" && request.cursor === secondCursor)).toBe(true);

  await page.goForward();
  await expect(page.getByRole("heading", { name: "Invoice evaluator" })).toBeVisible();
  await page.goForward();
  await expect(page.getByRole("searchbox", { name: "Search" })).toHaveValue("second-origin");
  await expect(page.getByText("Page 2", { exact: false })).toBeVisible();
});

test("Activity Definition long identities remain copyable within the 390px popover bounds", async ({ page }, testInfo) => {
  const longDefinition = structuredClone(definition());
  longDefinition.definition.definitionId = `definition-${"identity-segment-".repeat(9)}`;
  longDefinition.definition.activityTypeKey = `Contoso.${"LongActivityTypeSegment".repeat(5)}`;
  longDefinition.definition.headVersionId = `head-${"immutable-version-".repeat(8)}`;
  longDefinition.definition.recommendedVersionId = `recommended-${"immutable-version-".repeat(8)}`;
  longDefinition.definition.displayName = "Invoice processing rules for international accounts and regional policy groups";
  longDefinition.definition.description = "A long description used to check that the list row and disclosed identity fields stay inside the narrow viewport.";
  await mockActivityDefinitions(page, route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify(pageOf([longDefinition]))
  }));
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto("/?mode=activity-definitions");
  await expect(page.getByRole("heading", { name: "Activity Definitions" })).toBeVisible();
  await page.context().grantPermissions(["clipboard-read", "clipboard-write"]);
  const row = page.getByRole("row", { name: `Open Activity Definition ${longDefinition.definition.displayName}`, exact: true });
  const rowHeight = (await row.boundingBox())!.height;
  const copyDefinitionId = row.getByRole("button", { name: "Copy Definition ID", exact: true });
  await copyDefinitionId.focus();
  await page.keyboard.press("Enter");
  await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toBe(longDefinition.definition.definitionId);

  const disclosure = row.getByRole("button", { name: `Identifiers for ${longDefinition.definition.displayName}`, exact: true });
  await disclosure.focus();
  await page.keyboard.press("Enter");
  const dialog = page.getByRole("dialog", { name: `Activity Definition identifiers for ${longDefinition.definition.displayName}`, exact: true });
  await expect(dialog).toBeVisible();
  await expect(disclosure).toHaveAttribute("aria-expanded", "true");
  await page.keyboard.press("Escape");
  await expect(disclosure).toBeFocused();
  await expect(disclosure).toHaveAttribute("aria-expanded", "false");
  await page.keyboard.press("Space");
  await expect(dialog).toBeVisible();
  await expect(disclosure).toHaveAttribute("aria-expanded", "true");

  const copyActivityType = dialog.getByRole("button", { name: "Copy Activity Type Key", exact: true });
  await copyActivityType.focus();
  await page.keyboard.press("Space");
  await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toBe(longDefinition.definition.activityTypeKey);
  await expect(page.getByRole("heading", { name: "Activity Definitions" })).toBeVisible();

  const measurements = await page.locator(".wf-definition-identifiers-popover, .wf-list-identity-details, .wf-list-identity-details .studio-copyable-identifier")
    .evaluateAll(elements => elements.map(element => {
      const bounds = element.getBoundingClientRect();
      return { className: element.className, left: bounds.left, right: bounds.right, width: bounds.width };
    }));
  expect(measurements.length).toBeGreaterThanOrEqual(5);
  for (const measurement of measurements) {
    expect(measurement.left, `${measurement.className} left edge`).toBeGreaterThanOrEqual(-1);
    expect(measurement.right, `${measurement.className} right edge`).toBeLessThanOrEqual(391);
    expect(measurement.width, `${measurement.className} width`).toBeLessThanOrEqual(390);
  }
  const identityFields = await dialog.locator(".wf-list-identity-details").evaluate(details => {
    const detailsBounds = details.getBoundingClientRect();
    return Array.from(details.querySelectorAll<HTMLElement>(".studio-copyable-identifier")).map(field => {
      const label = field.querySelector<HTMLElement>(".studio-copyable-identifier__label")!.getBoundingClientRect();
      const value = field.querySelector<HTMLElement>(".studio-copyable-identifier__value")!.getBoundingClientRect();
      const bounds = field.getBoundingClientRect();
      return { labelTop: label.top, labelBottom: label.bottom, valueTop: value.top, left: bounds.left, right: bounds.right, detailsLeft: detailsBounds.left, detailsRight: detailsBounds.right };
    });
  });
  expect(identityFields.length).toBeGreaterThanOrEqual(3);
  for (const field of identityFields) {
    expect(field.labelTop, JSON.stringify(field)).toBeLessThan(field.valueTop);
    expect(field.labelBottom).toBeLessThanOrEqual(field.valueTop);
    expect(field.left).toBeGreaterThanOrEqual(field.detailsLeft - 1);
    expect(field.right).toBeLessThanOrEqual(field.detailsRight + 1);
  }
  expect((await row.boundingBox())!.height).toBe(rowHeight);
  expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(0);
  await page.screenshot({ path: testInfo.outputPath("activity-identities-390px.png"), fullPage: true });
});

test("Activity Definitions retains confirmed rows when refresh fails and keeps errors private", async ({ page }) => {
  let collectionReads = 0;
  let releaseRefresh!: () => void;
  let reportRefreshStarted!: () => void;
  const refreshStarted = new Promise<void>(resolve => { reportRefreshStarted = resolve; });
  const refreshResponse = new Promise<void>(resolve => { releaseRefresh = resolve; });
  await mockActivityDefinitions(page, async route => {
    collectionReads += 1;
    if (collectionReads === 1) return route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(collectionPage()) });
    reportRefreshStarted();
    await refreshResponse;
    return route.fulfill({ status: 500, contentType: "application/problem+json", body: JSON.stringify({ title: "hidden definition-99 secret failure" }) });
  });

  try {
    await page.goto("/?mode=activity-definitions");
    await expect(page.getByText("Invoice evaluator")).toBeVisible();
    const refresh = page.getByRole("button", { name: /^Refresh(?: activity definitions?)?$/i });
    const initialPresentation = await refresh.evaluate(button => {
      const style = getComputedStyle(button);
      const bounds = button.getBoundingClientRect();
      return { className: button.className, color: style.color, backgroundColor: style.backgroundColor, borderColor: style.borderColor, opacity: style.opacity, width: bounds.width, height: bounds.height };
    });

    await refresh.evaluate(button => (button as HTMLButtonElement).click());
    await refreshStarted;
    await expect(refresh).toBeEnabled();
    await expect(refresh).toHaveAttribute("aria-busy", "true");
    await expect(refresh).toHaveText("Refresh");
    expect(await refresh.evaluate(button => {
      const style = getComputedStyle(button);
      const bounds = button.getBoundingClientRect();
      return { className: button.className, color: style.color, backgroundColor: style.backgroundColor, borderColor: style.borderColor, opacity: style.opacity, width: bounds.width, height: bounds.height };
    })).toEqual(initialPresentation);

    releaseRefresh();
    await expect(page.getByText("Refresh failed; showing retained data")).toBeVisible();
    await expect(refresh).toBeEnabled();
    await expect(refresh).not.toHaveAttribute("aria-busy", "true");
    await expect(page.getByText("Invoice evaluator")).toBeVisible();
    await expect(page.getByText(/hidden definition-99 secret failure/)).toHaveCount(0);
  } finally {
    releaseRefresh();
  }
});

test("Activity Definition search keeps result positions stable while requests are pending", async ({ page }) => {
  let missingRequestCount = 0;
  let releaseMissingRequest!: () => void;
  let releaseFollowUpRequest!: () => void;
  let reportMissingRequestStarted!: () => void;
  let reportFollowUpRequestStarted!: () => void;
  const missingRequestStarted = new Promise<void>(resolve => { reportMissingRequestStarted = resolve; });
  const followUpRequestStarted = new Promise<void>(resolve => { reportFollowUpRequestStarted = resolve; });
  const missingRequestResponse = new Promise<void>(resolve => { releaseMissingRequest = resolve; });
  const followUpRequestResponse = new Promise<void>(resolve => { releaseFollowUpRequest = resolve; });

  await mockActivityDefinitions(page, async route => {
    const search = new URL(route.request().url()).searchParams.get("search");
    if (search === "missing") {
      missingRequestCount += 1;
      reportMissingRequestStarted();
      await missingRequestResponse;
      return route.fulfill({ json: pageOf([]) });
    }
    if (search === "follow-up") {
      reportFollowUpRequestStarted();
      await followUpRequestResponse;
      return route.fulfill({ json: pageOf([]) });
    }
    return route.fulfill({ json: collectionPage() });
  });

  try {
    await page.goto("/?mode=activity-definitions");
    const search = page.getByRole("searchbox", { name: "Search" });
    const table = page.locator(".studio-table-container.studio-collection-table");
    await expect(page.getByRole("row", { name: "Open Activity Definition Invoice evaluator" })).toBeVisible();
    const populatedTop = await table.evaluate(element => element.getBoundingClientRect().top);

    await search.fill("missing");
    await missingRequestStarted;
    const refresh = page.getByRole("button", { name: /^Refresh(?: activity definitions?)?$/i });
    await expect(refresh).toBeEnabled();
    await expect(refresh).not.toHaveAttribute("aria-busy", "true");
    await refresh.click();
    await expect(refresh).toBeEnabled();
    await expect(refresh).toHaveAttribute("aria-busy", "true");
    await refresh.click();
    await page.waitForTimeout(100);
    expect(missingRequestCount).toBe(1);
    await expect(page.getByRole("row", { name: "Open Activity Definition Invoice evaluator" })).toBeVisible();
    const populatedTopWhileSearching = await table.evaluate(element => element.getBoundingClientRect().top);
    expect(populatedTopWhileSearching).toBeCloseTo(populatedTop, 1);

    releaseMissingRequest();
    const emptyState = page.locator(".studio-collection-empty");
    await expect(page.getByRole("heading", { name: "No Activity Definitions match", exact: true })).toBeVisible();
    await expect(refresh).not.toHaveAttribute("aria-busy", "true");
    const emptyTop = await emptyState.evaluate(element => element.getBoundingClientRect().top);

    await search.fill("follow-up");
    await followUpRequestStarted;
    await expect(refresh).toBeEnabled();
    await expect(refresh).not.toHaveAttribute("aria-busy", "true");
    await expect(page.getByRole("heading", { name: "No Activity Definitions match", exact: true })).toBeVisible();
    const emptyTopWhileSearching = await emptyState.evaluate(element => element.getBoundingClientRect().top);
    expect(emptyTopWhileSearching).toBeCloseTo(emptyTop, 1);
  } finally {
    releaseMissingRequest();
    releaseFollowUpRequest();
  }

  await expect(page.getByRole("heading", { name: "No Activity Definitions match", exact: true })).toBeVisible();
});

test("Activity Definition draft management keeps parallel labels and supports blank plus exact clone creation", async ({ page }) => {
  const state = await mockActivityDraftManagement(page);
  await page.goto("/workflows/activity-definitions?definition=definition-1&section=drafts");

  await expect(page.getByText("Review", { exact: true })).toHaveCount(2);
  await expect(page.getByText("Draft draft-unlabeled", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Create parallel draft" }).click();
  await expect(page.getByRole("dialog", { name: "Create parallel draft" })).toBeVisible();
  await expect(page.getByRole("combobox", { name: "Implementation provider" })).toHaveValue("elsa.activity-graph|1");
  await page.getByRole("button", { name: "Create blank draft" }).click();

  await expect(page).toHaveURL(/definition=definition-1.*section=editor.*draft=draft-blank/);
  await expectSavedRevision(page, 1);
  expect(state.draftRequests[0]).toMatchObject({
    sourceVersionId: null,
    presentationLabel: null,
    provider: { providerKey: "elsa.activity-graph", schemaVersion: "1" },
    contract: { contractSchemaVersion: "1", inputs: [], outputs: [] }
  });

  await page.goto("/workflows/activity-definitions?definition=definition-1&section=versions&version=version-1");
  await expect(page.getByRole("button", { name: "Edit this version", exact: true })).toBeEnabled();

  await page.goto("/workflows/activity-definitions?definition=definition-1&section=versions&version=version-1&createDraftFrom=version-1");
  const dialog = page.getByRole("dialog", { name: "Create parallel draft" });
  await expect(dialog.getByRole("radio", { name: /Clone exact version/ })).toBeChecked();
  await dialog.getByRole("textbox", { name: /Draft label/ }).fill("Review");
  await dialog.getByRole("button", { name: "Clone exact version" }).click();

  await expect(page).toHaveURL(/definition=definition-1.*section=editor.*draft=draft-clone/);
  await expectSavedRevision(page, 1);
  expect(state.draftRequests[1]).toEqual({ sourceVersionId: "version-1", presentationLabel: "Review" });
  expect(state.sourceVersion).toEqual(sourceVersionDetail());
});

for (const width of [1440, 390]) {
  test(`Activity Definition version details expand in place with keyboard input (${width}px)`, async ({ page }, testInfo) => {
    await mockActivityDraftManagement(page);
    await page.setViewportSize({ width, height: 900 });
    await page.goto("/workflows/activity-definitions?definition=definition-1&section=versions");

    const breadcrumbs = page.getByRole("navigation", { name: "Breadcrumb", exact: true });
    await expect(page.getByRole("link", { name: "Designer", exact: true })).toHaveCount(0);
    await expect(breadcrumbs.getByRole("link", { name: /^activity definitions$/i })).toHaveAttribute("href", "/workflows/activity-definitions");
    await expect(breadcrumbs.locator('[aria-current="page"]')).toHaveText("Invoice evaluator");
    const versionRow = page.getByRole("button", { name: /1\.0\.0/ });
    await expect(versionRow).toContainText("Active");
    await expect(versionRow).toContainText("Recommended");
    const historyWidth = await page.locator(".ad-version-history").evaluate(element => element.getBoundingClientRect().width);
    expect(historyWidth).toBeLessThanOrEqual(Math.min(width, 1024) + 1);
    await page.screenshot({ path: testInfo.outputPath(`versions-${width}.png`) });
    await versionRow.focus();
    await page.keyboard.press("Enter");

    await expect(page).toHaveURL(/version=version-1/);
    await expect(versionRow).toHaveAttribute("aria-expanded", "true");
    const selected = page.getByLabel("Selected exact version");
    await expect(selected.getByText("Published inputs, outputs and outcomes")).toBeVisible();
    await expect(selected.getByRole("button", { name: "Download for another host" })).toBeVisible();
    const versionDetails = selected.locator("details.ad-version-details");
    await expect(versionDetails).toHaveJSProperty("open", false);
    await versionDetails.locator(":scope > summary").focus();
    await page.keyboard.press("Enter");
    await expect(versionDetails).toHaveAttribute("open", "");
    await expect(versionDetails.getByText("version-1", { exact: true })).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= document.documentElement.clientWidth)).toBe(true);
    await versionRow.focus();
    await page.keyboard.press("Enter");
    await expect(versionRow).toHaveAttribute("aria-expanded", "false");
    await expect(page).not.toHaveURL(/version=version-1/);
    await breadcrumbs.getByRole("link", { name: /^activity definitions$/i }).click();
    await expect(page).toHaveURL(/\/workflows\/activity-definitions(?:\?|$)/);
    await expect(breadcrumbs).toHaveCount(0);
  });
}

test("Activity Definition draft History returns to the exact editor and preserves upgrade-plan context", async ({ page }) => {
  const state = await mockActivityDefinitionAuthoring(page);
  await mockEditorEntry(page, state);
  await page.goto("/workflows/activity-definitions?definition=activity-def-browser&section=editor&draft=activity-draft-browser&returnPlan=plan-exact");

  const history = await openEditorHistory(page);
  await history.getByRole("button", { name: "Versions", exact: true }).click();
  await expect(page).toHaveURL(/section=versions.*originDraft=activity-draft-browser.*returnPlan=plan-exact/);

  await page.reload();
  const returnLink = page.getByRole("link", { name: "Designer", exact: true });
  await expect(returnLink).toHaveAttribute("href", /section=editor.*draft=activity-draft-browser.*returnPlan=plan-exact/);
  await returnLink.click();
  await expect(page).toHaveURL(/section=editor.*draft=activity-draft-browser.*returnPlan=plan-exact/);
});

test("Activity Definition published-version History returns to its origin after selection and reload", async ({ page }) => {
  await mockActivityVersionLifecycle(page);
  await page.goto("/workflows/activity-definitions?definition=definition-1&section=editor&version=version-1");

  const history = await openEditorHistory(page);
  await history.getByRole("button", { name: "Versions", exact: true }).click();
  await expect(page).toHaveURL(/section=versions.*originVersion=version-1/);
  const secondVersion = page.getByRole("button", { name: /2\.0\.0/ });
  await secondVersion.click();
  await expect(page).toHaveURL(/version=version-2.*originVersion=version-1/);
  await page.reload();

  const backToDesigner = page.getByRole("link", { name: "Designer", exact: true });
  await expect(backToDesigner).toHaveAttribute("href", /section=editor.*version=version-1/);
  await page.getByRole("tab", { name: "Drafts", exact: true }).click();
  await expect(page).toHaveURL(/section=drafts.*originVersion=version-1/);
  await page.getByRole("tab", { name: "Versions", exact: true }).click();
  await expect(backToDesigner).toHaveAttribute("href", /section=editor.*version=version-1/);
  await backToDesigner.click();
  await expect(page).toHaveURL(/section=editor.*version=version-1/);
  await expect(page).not.toHaveURL(/originVersion=/);
});

test("source-owned Activity Definition history stays exact and offers no denied mutable controls", async ({ page }) => {
  await mockActivityDraftManagement(page, { sourceOwned: true });
  await page.goto("/workflows/activity-definitions?definition=definition-1&section=versions&version=version-1");

  await expect(page.getByText("Provided by an installed module. Read-only in Studio.")).toBeVisible();
  await expect(page.getByRole("tab", { name: "Drafts" })).toHaveCount(0);
  const technicalDetails = page.locator("details.ad-technical-details").first();
  await expect(technicalDetails.locator("summary")).toHaveText("Technical details");
  await expect(page.getByText("contoso.catalog", { exact: true })).not.toBeVisible();
  await technicalDetails.locator("summary").click();
  await expect(page.getByText("contoso.catalog")).toBeVisible();
  await expect(page.getByText("invoice-source")).toBeVisible();
  await expect(page.getByLabel("Selected exact version")).toContainText("elsa.activity-graph");
  await expect(page.getByText("Inputs, outputs & outcomes")).toBeVisible();
  await expect(page.getByRole("button", { name: /Fork/ })).toHaveCount(0);
  await expect(page.getByRole("button", { name: /Create draft from/ })).toHaveCount(0);
});

test("source-owned Activity Definition overview shows the recommended contract without draft management", async ({ page }) => {
  await mockActivityDraftManagement(page, { sourceOwned: true });
  await page.goto("/workflows/activity-definitions?definition=definition-1&section=overview");

  await expect(page.locator(".ad-source-overview")).toContainText("Finance");
  await expect(page.getByText("Inputs, outputs & outcomes")).toBeVisible();
  await expect(page.getByText("Done", { exact: true })).toBeVisible();
  await expect(page.getByRole("tab", { name: "Drafts" })).toHaveCount(0);
  await expect(page.getByRole("button", { name: "Fork recommended version" })).toHaveCount(0);
});

test("source-owned Usage starts with inbound evidence for the recommended version", async ({ page }) => {
  const state = await mockActivityDependencyExplorer(page, { sourceOwned: true });
  await page.goto("/workflows/activity-definitions?definition=definition-1&section=relationships");

  await expect(page.getByRole("tab", { name: "Usage" })).toHaveAttribute("aria-selected", "true");
  await expect(page.getByRole("tab", { name: "Drafts" })).toHaveCount(0);
  await expect(page.getByRole("combobox", { name: "Version" })).toHaveValue("version-1");
  await expect(page.getByRole("radio", { name: "Used by" })).toBeChecked();
  await expect(page.getByText("workflow-use-a")).toBeVisible();
  expect(state.requestedUrls[0]).toContain("/versions/version-1/dependencies?direction=inbound");
});

test("source-owned Activity Definition fork reviews and applies only the recommended active version", async ({ page }) => {
  const state = await mockActivityFork(page);
  await page.goto("/workflows/activity-definitions?definition=definition-1");
  await openEditorDetails(page);

  await page.getByRole("button", { name: "Fork recommended version" }).click();
  const request = page.getByRole("dialog", { name: "Fork recommended activity version" });
  await expect(request.getByText("Studio does not offer an explicit version override")).toBeVisible();
  await expect(request.getByText("version-1")).toBeVisible();
  await expect(request.getByRole("combobox")).toHaveCount(1);
  await request.getByRole("button", { name: "Create fork preview" }).click();

  const review = page.getByRole("dialog", { name: "Review activity fork" });
  await expect(review.getByText("elsa.user.invoice-evaluator.forked")).toBeVisible();
  await expect(review.getByText("definition-fork")).toBeVisible();
  await expect(review.getByText("draft-fork")).toBeVisible();
  await review.getByRole("button", { name: "Apply reviewed fork" }).click();

  await expect(page).toHaveURL(/definition=definition-fork.*section=editor.*draft=draft-fork/);
  await expectSavedRevision(page, 1);
  expect(state.previewRequests).toHaveLength(1);
  expect(state.previewRequests[0]).toMatchObject({
    sourceVersionId: "version-1",
    targetProviderKey: "elsa.activity-graph",
    targetProviderSchemaVersion: "1"
  });
  expect(state.applyRequests).toHaveLength(1);
});

test("unsupported fork conversion and atomic collision preserve the source without opening a draft", async ({ page }) => {
  const unsupported = await mockActivityFork(page, "unsupported");
  await page.goto("/workflows/activity-definitions?definition=definition-1");
  await openEditorDetails(page);
  await page.getByRole("button", { name: "Fork recommended version" }).click();
  const unsupportedDialog = page.getByRole("dialog", { name: "Fork recommended activity version" });
  await unsupportedDialog.getByRole("button", { name: "Create fork preview" }).click();

  await expect(unsupportedDialog.getByRole("alert")).toContainText("exact provider conversion is unsupported");
  await expect(page).toHaveURL(/definition=definition-1/);
  expect(unsupported.applyRequests).toHaveLength(0);

  await page.unrouteAll({ behavior: "wait" });
  const collision = await mockActivityFork(page, "collision");
  await page.goto("/workflows/activity-definitions?definition=definition-1");
  await openEditorDetails(page);
  await page.getByRole("button", { name: "Fork recommended version" }).click();
  await page.getByRole("dialog").getByRole("button", { name: "Create fork preview" }).click();
  await page.getByRole("dialog", { name: "Review activity fork" }).getByRole("button", { name: "Apply reviewed fork" }).click();

  await expect(page.getByRole("dialog").getByRole("alert")).toContainText("reserved target identity is no longer available");
  await expect(page).toHaveURL(/definition=definition-1/);
  expect(collision.applyRequests).toHaveLength(1);
});

test("draft management dialog traps and restores focus, supports keyboard clone submission, and fits target layouts", async ({ page }) => {
  const state = await mockActivityDraftManagement(page);
  for (const width of [320, 768, 1024, 1440]) {
    await page.setViewportSize({ width, height: 900 });
    await page.goto("/workflows/activity-definitions?definition=definition-1&section=drafts");
    const opener = page.getByRole("button", { name: "Create parallel draft" });
    await opener.focus();
    await opener.press("Enter");
    const dialog = page.getByRole("dialog", { name: "Create parallel draft" });
    await expect(dialog).toBeVisible();
    await expect(dialog.getByRole("button", { name: "Close" })).toBeFocused();
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
    expect(overflow).toBeLessThanOrEqual(0);
    await page.keyboard.press("Escape");
    await expect(dialog).toHaveCount(0);
    await expect(opener).toBeFocused();
  }

  const opener = page.getByRole("button", { name: "Create parallel draft" });
  await opener.press("Enter");
  const dialog = page.getByRole("dialog", { name: "Create parallel draft" });
  const clone = dialog.getByRole("radio", { name: /Clone exact version/ });
  await clone.focus();
  await page.keyboard.press("Space");
  await expect(clone).toBeChecked();
  const version = dialog.getByRole("combobox", { name: "Published version" });
  await expect(version.locator("option")).toHaveCount(2);
  await version.selectOption("version-1");
  await expect(version).toHaveValue("version-1");
  await dialog.getByRole("textbox", { name: /Draft label/ }).fill("Keyboard clone");
  const submit = dialog.getByRole("button", { name: "Clone exact version" });
  await submit.focus();
  await page.keyboard.press("Enter");

  await expect(page).toHaveURL(/draft=draft-clone/);
  expect(state.draftRequests.at(-1)).toEqual({ sourceVersionId: "version-1", presentationLabel: "Keyboard clone" });
});

test("Activity Definition Test Run opens as a modal and shows compact results with disclosed details", async ({ page, context }, testInfo) => {
  await context.grantPermissions(["clipboard-read", "clipboard-write"]);
  const state = await mockActivityDefinitionAuthoring(page);
  state.validationMode = "valid";
  state.testRunStatuses = ["Pending", "Running", "Completed"];
  state.testRunOutputCount = 12;
  await createBrowserActivity(page);
  state.draft = {
    ...state.draft,
    contract: {
      ...state.draft.contract,
      inputs: [
        { ...browserContractInput(), default: { syntax: "Literal", value: "EUR" } },
        { ...browserContractInput(), referenceKey: "comment", name: "Comment", displayName: "Comment" },
        { ...browserContractInput(), referenceKey: "reference", name: "Reference", displayName: "Reference" }
      ]
    }
  };
  await page.reload();
  await page.setViewportSize({ width: 360, height: 900 });
  // The reload resets the collapsed graph-designer lifecycle section that holds the draft label.
  await openAdvancedDetails(page);
  await page.evaluate(() => {
    const observations: unknown[] = [];
    window.addEventListener("elsa:activity-definitions:observation", event => {
      observations.push((event as CustomEvent).detail);
    });
    (window as Window & { activityTestRunObservations?: unknown[] }).activityTestRunObservations = observations;
  });

  await page.getByRole("textbox", { name: /Draft label/ }).fill("Immediate Test Run");
  const draftUrl = page.url();
  const opener = page.getByRole("button", { name: "Test Run" });
  await opener.focus();
  await opener.press("Enter");
  const dialog = page.getByRole("dialog", { name: "Test run: Browser graph activity" });
  await expect(dialog).toBeVisible();
  await expect(dialog).toHaveAttribute("aria-modal", "true");
  await expect(dialog.getByRole("button", { name: "Close Test Run" })).toBeFocused();
  const modalLayout = await dialog.evaluate(element => {
    const backdrop = document.querySelector<HTMLElement>(".studio-dialog-overlay")!;
    const dialogBounds = element.getBoundingClientRect();
    const backdropBounds = backdrop.getBoundingClientRect();
    return {
      position: getComputedStyle(backdrop).position,
      backdropFilter: getComputedStyle(backdrop).backdropFilter,
      backdropTop: backdropBounds.top,
      backdropHeight: backdropBounds.height,
      dialogTop: dialogBounds.top,
      dialogBottom: dialogBounds.bottom,
      viewportHeight: window.innerHeight
    };
  });
  expect(modalLayout.position).toBe("fixed");
  expect(modalLayout.backdropFilter).toBe("blur(2px)");
  expect(modalLayout.backdropTop).toBe(0);
  expect(modalLayout.backdropHeight).toBe(modalLayout.viewportHeight);
  expect(modalLayout.dialogTop).toBeGreaterThanOrEqual(0);
  expect(modalLayout.dialogBottom).toBeLessThanOrEqual(modalLayout.viewportHeight);
  await page.keyboard.press("Escape");
  await expect(dialog).toHaveCount(0);
  await expect(opener).toBeFocused();
  await opener.press("Enter");
  await expect(dialog).toBeVisible();
  await expect(page).toHaveURL(draftUrl);
  await expect(dialog.getByRole("heading", { name: "Inputs" })).toBeVisible();
  await dialog.getByRole("combobox", { name: "Comment" }).selectOption("Null");
  await dialog.getByRole("combobox", { name: "Reference" }).selectOption("Value");
  await dialog.getByRole("textbox", { name: "Reference" }).fill("invoice-42");
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  expect(overflow).toBeLessThanOrEqual(0);

  await dialog.getByRole("button", { name: "Run test" }).click();
  await expect(dialog.getByText("Dispatch accepted")).toBeVisible();
  await expect(dialog.getByRole("region", { name: "Test run result" })).toBeVisible();
  await expect(dialog.getByText("Waiting for scheduling", { exact: true })).toBeVisible({ timeout: 10_000 });
  await expect.poll(() => state.latestTestRun?.status, { timeout: 15_000 }).toBe("Completed");
  await expect(dialog.getByText("Completed", { exact: true })).toBeVisible();
  await expect(dialog.getByText("Greeting", { exact: true })).toBeVisible();
  await expect(dialog.getByText("Hello, Ada!")).toBeVisible();
  await expect(dialog.getByText("Done", { exact: true })).toBeVisible();
  await expect(dialog.getByRole("region", { name: "Recorded inputs" })).toHaveCount(0);
  expect(state.testRunWrites).toBe(1);
  expect(state.lastTestRunRequest).toMatchObject({
    expectedRevision: 2,
    inputs: {
      currency: { state: "Absent" },
      comment: { state: "Present", value: null },
      reference: { state: "Present", value: "invoice-42" }
    }
  });
  expect(JSON.stringify(state.lastTestRunRequest)).not.toContain("EUR");
  const observations = await page.evaluate(() =>
    (window as Window & { activityTestRunObservations?: Array<Record<string, unknown>> })
      .activityTestRunObservations ?? []);
  expect(observations.filter(item => item.event === "test-run")).toEqual(
    expect.arrayContaining([
      { event: "test-run", surface: "editor", outcome: "dispatching" },
      { event: "test-run", surface: "editor", outcome: "accepted" },
      { event: "test-run", surface: "editor", outcome: "running" },
      { event: "test-run", surface: "editor", outcome: "completed" }
    ]));
  expect(JSON.stringify(observations)).not.toContain("activity-test-run-");
  expect(JSON.stringify(observations)).not.toContain("invoice-42");
  expect(JSON.stringify(observations)).not.toContain("wrapper-artifact-");
  expect(JSON.stringify(observations)).not.toContain("source-reference-");

  const workflowExecutionId = `workflow-execution-${"c".repeat(48)}`;
  const activityExecutionId = `outer-activity-${"d".repeat(48)}-1`;
  const artifactId = `wrapper-artifact-${"a".repeat(48)}-1`;
  const sourceReferenceId = `source-reference-${"b".repeat(48)}-1`;
  const testRunId = `activity-test-run-${"9".repeat(48)}-1`;
  const body = dialog.locator(".ad-test-run-body");
  await page.setViewportSize({ width: 360, height: 420 });
  await expect.poll(() => body.evaluate(element => element.scrollHeight > element.clientHeight)).toBe(true);
  const footer = dialog.locator(".studio-dialog-footer");
  await body.evaluate(element => { element.scrollTop = element.scrollHeight; });
  await expect(footer).toBeInViewport();
  await page.setViewportSize({ width: 390, height: 640 });
  await body.evaluate(element => { element.scrollTop = 0; });
  await expect.poll(() => body.evaluate(element => element.scrollHeight > element.clientHeight)).toBe(true);
  await page.screenshot({ path: testInfo.outputPath("activity-test-run-result.png") });
  await body.evaluate(element => { element.scrollTop = element.scrollHeight; });
  await expect(footer).toBeInViewport();
  await body.evaluate(element => { element.scrollTop = 0; });

  const details = dialog.locator("details.ad-test-run-details");
  await expect(details).toHaveJSProperty("open", false);
  await details.locator(":scope > summary").click();
  const recordedInputs = details.getByRole("region", { name: "Recorded inputs" });
  await expect(recordedInputs.getByText("invoice-42")).toBeVisible();
  const workflowLink = dialog.getByRole("link", { name: "Open Workflow execution" });
  const activityLink = dialog.getByRole("link", { name: "Open Outer activity execution" });
  const artifactLink = dialog.getByRole("link", { name: "Open Wrapper executable" });
  const sourceReferenceLink = dialog.getByRole("link", { name: "Open Source Reference" });
  await expect(workflowLink).toHaveAttribute("href", `/workflows/instances/${encodeURIComponent(workflowExecutionId)}`);
  await expect(activityLink).toHaveAttribute("href", `/workflows/instances/${encodeURIComponent(workflowExecutionId)}?activityExecutionId=${encodeURIComponent(activityExecutionId)}`);
  const executableUrl = `/workflows/executables/${encodeURIComponent(artifactId)}?ref=${encodeURIComponent(sourceReferenceId)}`;
  await expect(artifactLink).toHaveAttribute("href", executableUrl);
  await expect(sourceReferenceLink).toHaveAttribute("href", executableUrl);
  await expect(dialog.getByRole("link", { name: "Open Test Run" })).toHaveCount(0);
  await expect(workflowLink.locator("code")).toContainText("…");
  await dialog.getByRole("button", { name: "Copy Test Run ID" }).click();
  await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toBe(testRunId);
  await dialog.getByRole("button", { name: "Copy workflow execution ID" }).click();
  await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toBe(workflowExecutionId);
  for (const [label, value] of [
    ["Copy outer activity execution ID", activityExecutionId],
    ["Copy wrapper artifact ID", artifactId],
    ["Copy Source Reference ID", sourceReferenceId]
  ]) {
    await dialog.getByRole("button", { name: label }).click();
    await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toBe(value);
  }
  await expect(page).toHaveURL(draftUrl);
  await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);

  await dialog.getByRole("button", { name: "Open focused run data" }).click();
  await expect(page).toHaveURL(new RegExp(`/workflows/instances/${encodeURIComponent(workflowExecutionId)}\\?activityExecutionId=${encodeURIComponent(activityExecutionId)}`));
});

for (const [mode, expected] of [
  ["empty", "No output snapshots were recorded for this execution."],
  ["unavailable", "Output evidence is unavailable."]
] as const) {
  test(`Activity Definition Test Run reports ${mode} output evidence distinctly`, async ({ page }) => {
    const state = await mockActivityDefinitionAuthoring(page);
    state.validationMode = "valid";
    state.testRunStatuses = ["Completed"];
    state.testRunInspectionMode = mode;
    await createBrowserActivity(page);

    await page.getByRole("button", { name: "Test Run" }).click();
    const dialog = page.getByRole("dialog", { name: "Test run: Browser graph activity" });
    await dialog.getByRole("button", { name: "Run test" }).click();
    await expect(dialog.getByText(expected)).toBeVisible({ timeout: 5_000 });
    await expect(dialog.getByRole("button", { name: "Run again" })).toBeVisible();
    await expect(dialog.locator("details.ad-test-run-details")).toHaveJSProperty("open", false);
  });
}

test("Activity Definition Test Run keeps validation rejection out of Runtime dispatch", async ({ page }) => {
  const state = await mockActivityDefinitionAuthoring(page);
  await createBrowserActivity(page);

  const opener = page.getByRole("button", { name: "Test Run" });
  await opener.click();
  const dialog = page.getByRole("dialog", { name: "Test run: Browser graph activity" });
  await expect(dialog.getByRole("heading", { name: "Draft validation rejected revision 1" })).toBeVisible();
  await expect(dialog.getByText("The required outcome must be retained.")).toBeVisible();
  await expect(dialog.getByRole("button", { name: "Run test" })).toHaveCount(0);
  expect(state.testRunWrites).toBe(0);

  await dialog.getByRole("button", { name: "Close Test Run" }).click();
  await expect(dialog).toHaveCount(0);
  state.validationMode = "forbidden";
  await opener.click();
  const unauthorized = page.getByRole("dialog", { name: "Test run: Browser graph activity" });
  await expect(unauthorized.getByText("Test Run preparation failed")).toBeVisible();
  await expect(unauthorized).not.toContainText("hidden validation identity");
  expect(state.testRunWrites).toBe(0);
});

test("Activity Definition Test Run explains a pre-dispatch rejection and keeps ID copying usable in dark narrow layout", async ({ page, context }) => {
  await context.grantPermissions(["clipboard-read", "clipboard-write"]);
  const state = await mockActivityDefinitionAuthoring(page);
  state.validationMode = "valid";
  state.testRunMode = "preparation-rejected";
  await page.setViewportSize({ width: 390, height: 740 });
  await createBrowserActivity(page, "dark");
  const moreActions = page.locator("details.ad-authoring-more-actions");
  await moreActions.evaluate(element => { (element as HTMLDetailsElement).open = false; });

  await page.getByRole("button", { name: "Test Run" }).click();
  const dialog = page.getByRole("dialog", { name: "Test run: Browser graph activity" });
  await dialog.getByRole("button", { name: "Run test" }).click();
  await expect(dialog.getByText("A required activity input has no value or default.")).toBeVisible();
  await expect(dialog.getByText("No Runtime execution was started.", { exact: true })).toBeVisible();
  await expect(dialog.getByText("activity.test-run.required-input")).toHaveCount(0);
  expect(state.testRunWrites).toBe(1);

  const details = dialog.locator("details.ad-test-run-details");
  await details.locator(":scope > summary").click();
  await expect(details.getByText("Recorded inputs")).toHaveCount(0);
  await expect(details.getByText("Failure code")).toBeVisible();
  await expect(details.getByText("activity.test-run.required-input")).toBeVisible();
  await expect(details.getByText("Reserved workflow execution")).toBeVisible();
  await expect(dialog.getByRole("link")).toHaveCount(0);

  const copyButton = details.getByRole("button", { name: "Copy workflow execution ID" });
  const buttonSize = await copyButton.evaluate(element => {
    const bounds = element.getBoundingClientRect();
    const icon = element.querySelector("svg")!.getBoundingClientRect();
    return { width: bounds.width, height: bounds.height, iconWidth: icon.width, iconHeight: icon.height };
  });
  expect(buttonSize.width).toBeGreaterThanOrEqual(30);
  expect(buttonSize.height).toBeGreaterThanOrEqual(30);
  expect(buttonSize.iconWidth).toBeGreaterThanOrEqual(14);
  expect(buttonSize.iconHeight).toBeGreaterThanOrEqual(14);
  await copyButton.focus();
  await page.keyboard.press("Enter");
  await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toBe(`workflow-execution-${"c".repeat(48)}`);
});

test("Activity Definition Test Run separates Runtime rejection and reconciles ambiguous reruns idempotently", async ({ page }) => {
  const state = await mockActivityDefinitionAuthoring(page);
  state.validationMode = "valid";
  state.testRunMode = "dispatch-rejected";
  await createBrowserActivity(page);

  await page.getByRole("button", { name: "Test Run" }).click();
  const dialog = page.getByRole("dialog", { name: "Test run: Browser graph activity" });
  await dialog.getByRole("button", { name: "Run test" }).click();
  await expect(dialog.getByText("Runtime rejected dispatch")).toBeVisible();
  await expect(dialog.getByText("runtime.dispatch.denied")).toHaveCount(0);
  await expect(dialog.getByRole("link")).toHaveCount(0);
  const rejectionDetails = dialog.locator("details.ad-test-run-details");
  await rejectionDetails.locator(":scope > summary").click();
  await expect(rejectionDetails.getByText("runtime.dispatch.denied")).toBeVisible();

  state.testRunMode = "ambiguous";
  state.testRunReceiptMisses = 1;
  await dialog.getByRole("button", { name: "Run again" }).click();
  await expect(dialog.getByText(/dispatch response was ambiguous/i)).toBeVisible();
  await expect(dialog.getByText("Dispatch accepted")).toBeVisible({ timeout: 5_000 });
  const details = dialog.locator("details.ad-test-run-details");
  await details.locator(":scope > summary").click();
  await expect(details.getByText("Rerun history (2)")).toBeVisible();
  expect(state.testRunWrites).toBe(2);
  expect(state.testRunReceiptLookups).toBeGreaterThanOrEqual(1);
  expect(new Set(state.testRunIdempotencyKeys).size).toBe(2);
});

test("Activity Definition Test Run cancels active evidence and distinguishes full expiry on rerun", async ({ page }) => {
  const state = await mockActivityDefinitionAuthoring(page);
  state.validationMode = "valid";
  state.testRunStatuses = ["Running"];
  await createBrowserActivity(page);

  await page.getByRole("button", { name: "Test Run" }).click();
  const dialog = page.getByRole("dialog", { name: "Test run: Browser graph activity" });
  await dialog.getByRole("button", { name: "Run test" }).click();
  await expect(dialog.getByText("Activity Definition is running")).toBeVisible({ timeout: 5_000 });
  await dialog.getByRole("button", { name: "Cancel Test Run" }).click();
  await expect(dialog.getByText("Cancelled", { exact: true })).toBeVisible();
  expect(state.testRunCancellations).toBe(1);

  state.testRunExpired = true;
  state.testRunStatuses = ["Completed"];
  await dialog.getByRole("button", { name: "Run again" }).click();
  await expect(dialog.getByText("Test Run data expired")).toBeVisible({ timeout: 5_000 });
  const details = dialog.locator("details.ad-test-run-details");
  await details.locator(":scope > summary").click();
  await expect(details.getByText("Neither its Source Reference nor run data remains available.")).toBeVisible();
  await expect(dialog.getByRole("link")).toHaveCount(0);
  await expect(details.getByText("Rerun history (2)")).toBeVisible();
  expect(state.testRunWrites).toBe(2);
});

test("Activity Definition lifecycle review moves recommendation, retires, clears, restores, revokes, reconciles, and rejects stale state", async ({ page }) => {
  await page.addInitScript(() => localStorage.setItem("elsa-studio-time-zone", "UTC"));
  test.setTimeout(60_000);
  const state = await mockActivityVersionLifecycle(page);
  await page.goto("/workflows/activity-definitions?definition=definition-1&section=versions&version=version-2");

  await page.getByRole("button", { name: "Make recommended" }).click();
  let dialog = page.getByRole("dialog", { name: "Move recommended version" });
  await expect(dialog).toContainText("Existing placed occurrences");
  await dialog.getByRole("textbox", { name: /Reason/ }).fill("Validated rollout");
  await dialog.getByRole("checkbox", { name: /I reviewed/ }).check();
  await dialog.getByRole("button", { name: "Move recommendation" }).click();
  await expect(dialog).toHaveCount(0);
  expect(state.recommendationRequests.at(-1)).toEqual({
    expectedDefinitionHeadVersionId: "version-2",
    expectedRecommendedVersionId: "version-1",
    recommendedVersionId: "version-2",
    expectedRecommendedVersionLifecycle: "Active",
    reason: "Validated rollout"
  });

  await page.getByRole("button", { name: "Retire", exact: true }).click();
  dialog = page.getByRole("dialog", { name: "Retire activity version" });
  await expect(dialog.getByRole("combobox", { name: "Exact replacement" })).toHaveValue("version-1");
  await dialog.getByRole("textbox", { name: /Reason/ }).fill("Superseded");
  await dialog.getByRole("checkbox", { name: /I reviewed/ }).check();
  await dialog.getByRole("button", { name: "Retire exact version" }).click();
  await expect(dialog).toHaveCount(0);
  expect(state.lifecycleRequests.at(-1)).toMatchObject({
    action: "retire",
    versionId: "version-2",
    body: {
      expectedLifecycle: "Active",
      recommendationDecision: {
        disposition: "Replace",
        replacementVersionId: "version-1",
        expectedReplacementLifecycle: "Active"
      }
    }
  });

  await page.goto("/workflows/activity-definitions?definition=definition-1&section=versions&version=version-1");
  await page.getByRole("button", { name: "Retire", exact: true }).click();
  dialog = page.getByRole("dialog", { name: "Retire activity version" });
  await dialog.getByRole("radio", { name: "Continue with no recommended version" }).check();
  await dialog.getByRole("textbox", { name: /Reason/ }).fill("No supported default");
  await dialog.getByRole("checkbox", { name: /I reviewed/ }).check();
  await dialog.getByRole("button", { name: "Retire exact version" }).click();
  await expect(dialog).toHaveCount(0);
  expect(state.recommendedVersionId).toBeNull();
  expect(state.lifecycleRequests.at(-1)).toMatchObject({
    action: "retire",
    versionId: "version-1",
    body: {
      expectedLifecycle: "Active",
      recommendationDecision: {
        expectedDefinitionHeadVersionId: "version-2",
        expectedRecommendedVersionId: "version-1",
        disposition: "Clear"
      }
    }
  });

  await page.goto("/workflows/activity-definitions?definition=definition-1&section=versions&version=version-2");
  state.ambiguousNext = true;
  await page.getByRole("button", { name: "Restore", exact: true }).click();
  dialog = page.getByRole("dialog", { name: "Restore activity version" });
  await expect(dialog).toContainText("Restoration does not recommend it automatically");
  await dialog.getByRole("textbox", { name: /Reason/ }).fill("Incident cleared");
  await dialog.getByRole("checkbox", { name: /I reviewed/ }).check();
  await dialog.getByRole("button", { name: "Restore exact version" }).click();
  await expect(dialog).toHaveCount(0);
  await expect(page.locator('button[aria-controls="activity-version-details-version-2"]')).toContainText("Active");
  expect(state.recommendedVersionId).toBeNull();

  await page.goto("/workflows/activity-definitions?definition=definition-1&section=versions&version=version-1");
  await page.getByRole("button", { name: "Revoke", exact: true }).click();
  dialog = page.getByRole("dialog", { name: "Revoke activity version" });
  await expect(dialog.getByText("AuthoritativeDirect")).toBeVisible();
  await expect(dialog.getByText("DerivedProjection")).toBeVisible();
  await expect(dialog).toContainText("Jul 18, 2026, 12:00:00 PM UTC+00:00");
  await expect(dialog).toContainText(/run data are preserved/i);
  await dialog.getByRole("textbox", { name: /Type semantic version/ }).fill("1.0.0");
  await dialog.getByRole("textbox", { name: /Reason/ }).fill("Security response");
  await dialog.getByRole("checkbox", { name: /I reviewed/ }).check();
  await dialog.getByRole("button", { name: "Revoke exact version permanently" }).click();
  await expect(dialog).toHaveCount(0);
  expect(state.versions["version-1"].lifecycle).toBe("Revoked");

  await page.goto("/workflows/activity-definitions?definition=definition-1&section=versions&version=version-2");
  state.staleNext = true;
  await page.getByRole("button", { name: "Make recommended" }).click();
  dialog = page.getByRole("dialog", { name: "Move recommended version" });
  await dialog.getByRole("textbox", { name: /Reason/ }).fill("Stale attempt");
  await dialog.getByRole("checkbox", { name: /I reviewed/ }).check();
  await dialog.getByRole("button", { name: "Move recommendation" }).click();
  await expect(dialog.getByRole("alert")).toContainText("changed after review");
  await expect(dialog).not.toContainText("hidden lifecycle identity");
  expect(state.recommendedVersionId).toBeNull();
});

test("Activity Definition dependency explorer keeps exact snapshot pages, repeated occurrences, paths, cursor recovery, and private failures separate", async ({ page }) => {
  await page.addInitScript(() => localStorage.setItem("elsa-studio-time-zone", "UTC"));
  test.setTimeout(90_000);
  const state = await mockActivityDependencyExplorer(page);
  await page.goto("/workflows/activity-definitions?definition=definition-1&section=relationships");

  const root = page.getByRole("combobox", { name: "Version" });
  await root.selectOption("version-1");
  const scanDetails = page.locator("details.ad-scan-details");
  await scanDetails.locator("summary").click();
  await expect(page.getByText("AuthoritativeDirect")).toBeVisible();
  await expect(page.getByText("occurrence-a")).toBeVisible();
  await expect(page.getByText("occurrence-b")).toBeVisible();
  const occurrence = page.getByRole("row", { name: /occurrence-a/ });
  await occurrence.getByText("occurrence-a", { exact: true }).click();
  await expect(occurrence.getByRole("button", { name: "View path" })).toHaveAttribute("aria-pressed", "true");
  await expect(page.getByText("Complete cycle path")).toBeVisible();
  await expect(page.locator(".ad-dependency-path")).toHaveCount(1);

  await page.getByRole("button", { name: "Load next page" }).click();
  await expect(page.getByText("occurrence-c")).toBeVisible();
  await expect(page.getByText("3 visible rows · 2 server pages")).toBeVisible();

  await page.getByRole("radio", { name: "Used by" }).check();
  await expect(page.getByText("workflow-use-a")).toBeVisible();
  await expect(page.getByText("DerivedProjection")).toBeAttached();
  const scanSummary = scanDetails.locator("summary");
  await scanSummary.focus();
  await page.keyboard.press("Enter");
  await expect(scanDetails).toHaveJSProperty("open", true);
  await expect(page.getByText("DerivedProjection")).toBeVisible();
  await expect(page.getByText("Jul 18, 2026, 12:00:00 PM UTC+00:00")).toBeVisible();
  await expect(page.getByText("workflow-use-a")).toBeVisible();
  await scanSummary.focus();
  await page.keyboard.press("Enter");
  await expect(scanDetails).toHaveJSProperty("open", false);
  await page.keyboard.press("Enter");
  await expect(scanDetails).toHaveJSProperty("open", true);
  await expect(page.getByText("DerivedProjection")).toBeVisible();

  state.nextFailure = 409;
  await page.locator("details.ad-dependency-advanced summary").click();
  await page.getByRole("radio", { name: "Include indirect" }).check();
  await expect(page.getByText("transitive-confirmed")).toBeVisible();
  await page.getByRole("button", { name: "Load next page" }).click();
  await expect(page.locator(".ad-stale-warning")).toContainText("next page did not match this version, filters, or snapshot");
  await expect(page.getByText("transitive-confirmed")).toBeVisible();
  await expect(page.getByText("hidden-owner-from-conflict")).toHaveCount(0);
  await page.getByRole("button", { name: "Restart scan" }).click();
  await expect(page.getByText("transitive-restarted")).toBeVisible();

  state.nextFailure = 410;
  await page.getByRole("button", { name: "Load next page" }).click();
  await expect(page.locator(".ad-stale-warning")).toContainText("The snapshot is no longer available");
  await expect(page.getByText("transitive-restarted")).toBeVisible();

  state.privateRootStatus = 403;
  await root.selectOption("version-2");
  await expect(page.locator(".ad-inline-error")).toContainText("No identities or counts are shown");
  await expect(page.getByText("hidden-private-owner")).toHaveCount(0);
  state.privateRootStatus = 404;
  await root.selectOption("version-3");
  await expect(page.locator(".ad-inline-error")).toContainText("No identities or counts are shown");
  expect(state.requestedUrls.some(url => url.includes("direction=inbound") && url.includes("transitive=true"))).toBe(true);
});

for (const theme of ["light", "dark"]) {
  for (const width of [1440, 360]) {
    test(`Activity member settings retain edits and align controls (${theme}, ${width})`, async ({ page }, info) => {
      await mockActivityDefinitionAuthoring(page);
      await page.setViewportSize({ width, height: 1000 });
      await createBrowserActivity(page, theme);
      await page.locator("details.ad-authoring-advanced, details.ad-technical-disclosure").first().locator("summary").click();
      await page.getByRole("tab", { name: "Inputs (0)", exact: true }).click();
      await page.getByRole("button", { name: "Add input", exact: true }).click();
      await page.getByRole("textbox", { name: "Input name", exact: true }).fill("Topic");
      await page.getByRole("button", { name: "Add input", exact: true }).last().click();
      const member = page.locator("[data-contract-kind='input'][data-contract-selected='true']");
      await member.getByRole("combobox", { name: "Default", exact: true }).selectOption("literal");
      await member.getByRole("textbox", { name: "Value", exact: true }).fill("A pending topic");
      await page.screenshot({ path: info.outputPath("general.png"), fullPage: true });
      const general = member.getByRole("tab", { name: "General", exact: true });
      await general.focus();
      await general.press("ArrowRight");
      await expect(member.getByRole("tab", { name: "Presentation", exact: true })).toBeFocused();
      const displayName = member.getByRole("textbox", { name: /^Display name/ });
      const category = member.getByRole("combobox", { name: /^Category/ });
      await displayName.fill("Writing topic");
      await category.fill("Writing");
      const a = (await displayName.boundingBox())!, b = (await category.boundingBox())!;
      expect(a.height).toBe(b.height);
      if (width > 760) expect(Math.abs(a.y - b.y)).toBeLessThanOrEqual(1);
      await page.screenshot({ path: info.outputPath("presentation.png"), fullPage: true });
      await member.getByRole("tab", { name: "Advanced", exact: true }).click();
      const key = member.getByRole("textbox", { name: "Stable reference key", exact: true });
      await key.fill("writing-topic");
      const apply = member.getByRole("button", { name: "Apply key", exact: true });
      expect((await apply.boundingBox())!.x).toBeGreaterThan((await key.boundingBox())!.x);
      await apply.click();
      await expect(apply).toBeDisabled();
      await member.getByRole("tab", { name: "Advanced", exact: true }).click();
      await expect(member.getByRole("combobox", { name: "Storage provider", exact: true })).toBeVisible();
      await page.screenshot({ path: info.outputPath("advanced.png"), fullPage: true });
      await general.click();
      await expect(member.getByRole("textbox", { name: "Value", exact: true })).toHaveValue("A pending topic");
      await member.getByRole("button", { name: "Apply default", exact: true }).click();
      await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    });
  }
}

test("Activity Definition create, graph autosave, reload, conflict preservation, and recovery", async ({ page }) => {
  const state = await mockActivityDefinitionAuthoring(page);
  await page.goto("/?mode=activity-definitions");
  await expect(page.getByText("No designed activities yet")).toBeVisible();

  await page.locator(".studio-page-header").getByRole("button", { name: "New activity definition" }).click();
  await expect(page.getByText("Implementation type")).toHaveCount(0);
  await page.getByRole("textbox", { name: "Display name" }).fill("Browser graph activity");
  await expect(page.getByRole("textbox", { name: "Activity type key" })).toHaveValue("elsa.user.browser-graph-activity");
  const category = page.getByRole("combobox", { name: "Category" });
  await category.focus();
  await expect(page.getByRole("listbox", { name: "Category suggestions" })).toBeVisible();
  await page.keyboard.press("Tab");
  await expect(page.getByRole("textbox", { name: "Activity type key" })).toBeFocused();
  await category.fill("Browser tests");
  await selectSequenceComposition(page);
  await page.getByRole("button", { name: "Create" }).click();

  await expect(page).toHaveURL(/definition=activity-def-browser.*section=editor.*draft=activity-draft-browser/);
  await expectSavedRevision(page, 1);
  await page.getByRole("tab", { name: /^Inputs \(\d+\)$/ }).click();
  await page.getByRole("button", { name: "Add input", exact: true }).click();
  await page.getByRole("textbox", { name: "Input name", exact: true }).fill("Customer note");
  await page.getByRole("button", { name: "Add input", exact: true }).last().click();
  const contractInput = page.getByRole("region", { name: "Customer note", exact: true });
  await expect(contractInput).toBeVisible();
  // Each edit below is an explicit saved boundary. Browser interactions can exceed the
  // debounce window on a loaded runner, so separate changes must not assume one PUT.
  await expectSavedRevision(page, 2);
  // The declared type governs null support. Check the optional input before setting an explicit null.
  await expect(contractInput.getByRole("checkbox", { name: "Customer note required" })).not.toBeChecked();
  await expect(contractInput.getByRole("combobox", { name: /^Default/ })).toHaveValue("none");
  expect(state.draft.contract.inputs[0]).toMatchObject({
    type: { alias: "String", collectionKind: "Single" }, isRequired: false, default: null
  });
  await contractInput.getByRole("textbox", { name: "Description" }).fill("Optional note");
  await expectSavedRevision(page, 3);
  await contractInput.getByRole("combobox", { name: /^Default/ }).selectOption("null");
  await contractInput.getByRole("button", { name: "Apply default" }).click();
  await expectSavedRevision(page, 4);
  await page.getByRole("tab", { name: "Designer" }).click();
  await expect(page.locator("[data-graph-root-location]")).toContainText("Sequence");
  await addPaletteActivity(page, "Write line");
  await expectSavedRevision(page, 5);
  await expect(page.locator(".wf-sequence-step").getByText("Write line", { exact: true })).toHaveCount(1);
  await addPaletteActivity(page, "Delay");
  await expectSavedRevision(page, 6);
  await expect(page.locator(".wf-sequence-step").getByText("Delay", { exact: true })).toHaveCount(1);

  await page.reload();
  await expectSavedRevision(page, 6);
  await page.getByRole("tab", { name: /^Inputs \(\d+\)$/ }).click();
  await page.getByRole("button", { name: "Edit input Customer note", exact: true }).click();
  await expect(contractInput.getByRole("textbox", { name: "Description" })).toHaveValue("Optional note");
  await expect(contractInput.getByRole("combobox", { name: /^Default/ })).toHaveValue("null");
  await page.getByRole("tab", { name: "Designer" }).click();
  await expect(page.locator(".wf-sequence-step").getByText("Write line", { exact: true })).toHaveCount(1);
  await expect(page.locator(".wf-sequence-step").getByText("Delay", { exact: true })).toHaveCount(1);
  await selectSequenceStep(page, "Write line");
  await page.getByRole("button", { name: "Delete", exact: true }).click();
  const removeConfirmation = page.getByRole("dialog");
  await expect(removeConfirmation).toContainText("Delete this activity and any nested graph content? This change will autosave.");
  await expect(removeConfirmation.getByRole("button", { name: "Delete", exact: true })).toHaveAttribute("data-tone", "danger");
  await removeConfirmation.getByRole("button", { name: "Cancel", exact: true }).click();
  await expect(page.locator(".wf-sequence-step").getByText("Write line", { exact: true })).toHaveCount(1);
  await expectSavedRevision(page, 6);

  state.conflictNextSave = true;
  await selectSequenceStep(page, "Delay");
  await page.getByRole("button", { name: "Move activity up" }).click();
  await expect(page.getByText("Local work preserved")).toBeVisible();
  await expect(page.getByText(/server draft advanced to revision 7/i)).toBeVisible();
  await expect(page.locator(".wf-sequence-step").getByText("Delay", { exact: true })).toHaveCount(1);
  await page.getByRole("button", { name: "Create parallel recovery draft" }).click();

  await expect(page).toHaveURL(/draft=activity-draft-recovery/);
  await expectSavedRevision(page, 1);
  await expect(page.locator(".wf-sequence-step").getByText("Delay", { exact: true })).toHaveCount(1);
  expect(state.conflictCopyPayload).toMatchObject({ rootActivity: { activityVersionId: "sequence-v1", structure: { payload: { activities: [
    { activityVersionId: "delay-v1" },
    { activityVersionId: "write-line-v1" }
  ] } } } });
  expect(state.draft.contract.inputs[0]).not.toHaveProperty("isNullable");
  expect(state.draft.contract).toMatchObject({ inputs: [{ referenceKey: "customer-note", description: "Optional note", type: { alias: "String", collectionKind: "Single" }, isRequired: false, default: { syntax: "Literal", value: null }, storageDriverKey: "elsa.json", durability: "Required" }] });
});

test("Activity Definition activity removal uses Studio confirmations in the inspector and sequence", async ({ page }) => {
  const state = await mockActivityDefinitionAuthoring(page);
  await createBrowserActivity(page);
  await addPaletteActivity(page, "Write line");
  await addPaletteActivity(page, "Delay");
  await expectSavedRevision(page, 2);

  await selectSequenceStep(page, "Delay");
  const deleteSequenceStep = page.getByRole("button", { name: "Delete Delay", exact: true });
  await deleteSequenceStep.focus();
  await deleteSequenceStep.press("Enter");
  let confirmation = page.getByRole("dialog");
  await expect(confirmation).toContainText("Delete this activity and any nested graph content? This change will autosave.");
  await confirmation.getByRole("button", { name: "Cancel", exact: true }).click();
  await expect(page.locator(".wf-sequence-step").getByText("Delay", { exact: true })).toHaveCount(1);
  await expectSavedRevision(page, 2);

  await selectSequenceStep(page, "Delay");
  await deleteSequenceStep.focus();
  await deleteSequenceStep.press("Enter");
  confirmation = page.getByRole("dialog");
  await confirmation.getByRole("button", { name: "Delete", exact: true }).click();
  await expect(page.locator(".wf-sequence-step").getByText("Delay", { exact: true })).toHaveCount(0);
  await expectSavedRevision(page, 3);

  await selectSequenceStep(page, "Write line");
  const removeInspectorActivity = page.getByRole("button", { name: "Delete", exact: true });
  await removeInspectorActivity.focus();
  await removeInspectorActivity.press("Enter");
  confirmation = page.getByRole("dialog");
  await expect(confirmation).toContainText("Delete this activity and any nested graph content? This change will autosave.");
  await confirmation.getByRole("button", { name: "Delete", exact: true }).click();
  await expect(page.locator(".wf-sequence-step").getByText("Write line", { exact: true })).toHaveCount(0);
  await expectSavedRevision(page, 4);
  expect(state.draft.revision).toBe(4);
});

test("Activity Definition provider contract proposals require review and apply an exact saved revision", async ({ page }) => {
  const state = await mockActivityDefinitionAuthoring(page);
  await createBrowserActivity(page);

  await page.getByRole("tab", { name: /^Inputs \(\d+\)$/ }).click();
  const suggestions = page.locator("details.ad-interface-suggestions");
  await expect(suggestions.getByText("Technical details", { exact: true }).first()).toBeAttached();
  await expect(suggestions.getByText("Technical details", { exact: true })).toHaveCount(2);
  await page.locator("details.ad-interface-suggestions > summary").click();
  await expect(page.getByText("Add input Currency")).toBeVisible();
  await expect(page.getByText("1 of 1 changes selected")).toBeVisible();
  expect(state.proposalApplies).toBe(0);
  expect(state.draft.revision).toBe(1);

  await page.getByRole("button", { name: "Apply selected changes" }).click();
  await expectSavedRevision(page, 2);
  await expect(page.locator("button[data-member-kind='input'][data-member-reference-key='currency']")).toBeVisible();
  expect(state.proposalApplies).toBe(1);
  expect(state.lastProposalApply).toEqual({
    expectedRevision: 1,
    expectedProviderKey: "elsa.activity-graph",
    expectedProviderSchemaVersion: "1",
    expectedManifestFingerprint: "sha256:1",
    proposalFingerprint: "sha256:proposal-1",
    selectedChangeIds: ["input:add:currency"]
  });
});

test("Activity Definition validation distinguishes valid, invalid, unavailable, forbidden, missing, unknown, and stale outcomes", async ({ page }) => {
  const state = await mockActivityDefinitionAuthoring(page);
  await page.goto("/?mode=activity-definitions");
  await page.locator(".studio-page-header").getByRole("button", { name: "New activity definition" }).click();
  await page.getByRole("textbox", { name: "Display name" }).fill("Diagnostic browser activity");
  await page.getByRole("button", { name: "Create" }).click();
  await expectSavedRevision(page, 1);
  await openAdvancedDetails(page);

  state.validationMode = "invalid";
  await page.getByRole("button", { name: "Validate saved revision" }).click();
  await expect(page.getByText("Draft rejected")).toBeVisible();
  await expect(page.getByLabel("Diagnostic severity counts")).toContainText("2 errors");
  await expect(page.getByLabel("Diagnostic severity counts")).toContainText("2 warnings");

  const contractDiagnostic = page.getByRole("button", { name: "Focus activity.contract.outcome-required" });
  await contractDiagnostic.click();
  await expect(page.locator("[data-contract-field='referenceKey']")).toBeDisabled();
  const focusedContractContext = page.locator(":focus");
  await expect(focusedContractContext).toHaveAccessibleName("Stable reference key");
  await expect(focusedContractContext.locator("input, select, textarea")).toHaveCount(1);
  await expect(focusedContractContext.locator("[data-contract-field='referenceKey']")).toHaveCount(1);
  await expect(page.getByRole("tab", { name: /^Outcomes \(\d+\)$/ })).toHaveAttribute("aria-selected", "true");
  await page.getByRole("button", { name: "Return to diagnostic" }).click();
  await expect(contractDiagnostic).toBeFocused();

  await page.getByRole("button", { name: "Focus activity.graph.root-required" }).click();
  await expect(page.locator("[data-graph-root-location]")).toBeFocused();
  await expect(page.getByRole("tab", { name: "Designer" })).toHaveAttribute("aria-selected", "true");
  await page.getByRole("button", { name: "Return to diagnostic" }).click();

  await page.getByRole("button", { name: "Focus activity.future-location" }).click();
  await expect(page.getByText(/exact diagnostic location is unavailable/i)).toBeVisible();

  const missingProviderDiagnostic = page.getByRole("button", { name: "Focus activity.provider.editor-unavailable" });
  await missingProviderDiagnostic.click();
  await expect(page.getByText(/exact diagnostic location is unavailable/i)).toBeVisible();
  await expect(missingProviderDiagnostic).toBeFocused();
  await expect(missingProviderDiagnostic).toBeVisible();
  await expect(page.getByRole("button", { name: "Return to diagnostic" })).toHaveCount(0);
  await expect(page.getByText("hidden.provider")).toHaveCount(0);
  await expect(page.getByText("hidden-provider-subject-id")).toHaveCount(0);

  state.validationMode = "valid";
  await openAdvancedDetails(page);
  await page.getByRole("button", { name: "Validate saved revision" }).click();
  await page.locator(".ad-diagnostics-panel > details > summary").click();
  await expect(page.getByText("Valid draft")).toBeVisible();
  await expect(page.getByText(/Revision 1 passed validation/)).toBeVisible();

  state.validationMode = "forbidden";
  await openAdvancedDetails(page);
  await page.getByRole("button", { name: "Validate saved revision" }).click();
  await expect(page.getByText(/Draft validation is not authorized/)).toBeVisible();
  await expect(page.getByText("hidden validation identity")).toHaveCount(0);

  state.validationMode = "not-found";
  await page.getByRole("button", { name: "Validate saved revision" }).click();
  await expect(page.getByText(/exact authorized draft could not be confirmed/)).toBeVisible();
  await expect(page.getByText("hidden validation identity")).toHaveCount(0);

  state.validationMode = "unavailable";
  await page.getByRole("button", { name: "Validate saved revision" }).click();
  await expect(page.getByText(/Draft validation is unavailable/)).toBeVisible();
  await expect(page.getByText("hidden validation identity")).toHaveCount(0);

  state.validationMode = "stale";
  await page.getByRole("button", { name: "Validate saved revision" }).click();
  await expect(page.getByText(/backend rejected validation/)).toBeVisible();
  await expect(page.getByText(/server draft advanced to revision 2/i)).toBeVisible();
  await page.getByText("About validation and Test Run", { exact: true }).click();
  await expect(page.getByText(/Runtime rejection is reported by the Test Run experience/)).toBeVisible();
});

test("Activity Graph diagnostics focus accessible root context while the exact control is pending", async ({ page }) => {
  const state = await mockActivityDefinitionAuthoring(page);
  await createBrowserActivity(page);
  await expectSavedRevision(page, 1);

  state.draft = {
    ...state.draft,
    provider: { ...state.draft.provider, payload: initialGraphPayload() }
  };
  state.catalogBlocked = true;
  await page.reload();
  state.validationMode = "invalid";
  await openAdvancedDetails(page);
  await page.getByRole("button", { name: "Validate saved revision" }).click();
  await page.getByRole("button", { name: "Focus activity.graph.root-required" }).click();
  await expect(page.locator("[data-graph-root-location]")).toBeFocused();
  await expect(page.getByText(/Focused the provider-owned Activity Graph location/)).toBeVisible();
  state.releaseCatalog();
});

for (const width of [360, 390, 1440]) {
  test(`keeps the graph editor Save icon compact at ${width}px`, async ({ page }) => {
    await mockActivityDefinitionAuthoring(page);
    await page.setViewportSize({ width, height: 900 });
    await createBrowserActivity(page);
    await expect(page.locator(".ad-draft-editor")).toHaveClass(/is-graph-designer/);
    await expect(page.locator(".ad-authoring-toolbar-actions > .wf-save-button")).toHaveCSS("width", "32px");
  });
}

for (const theme of ["light", "dark"]) {
  for (const width of [320, 768, 1024, 1440, 2048]) {
    test(`keeps activity authoring actions stationary through publication status changes at ${width}px in ${theme}`, async ({ page }, testInfo) => {
      const state = await mockActivityDefinitionAuthoring(page);
      await page.setViewportSize({ width, height: 900 });
      await createBrowserActivity(page, theme);
      await expect(page.locator(".wf-editor-title > strong")).toBeVisible();
      await openMoreActions(page);
      await page.locator("details.ad-authoring-advanced > summary").click();
      const toolbar = page.locator(".ad-authoring-toolbar-actions");
      const actions = [toolbar.locator(".wf-save-button"), toolbar.locator(".studio-split-button-primary"), toolbar.locator(".wf-run-button"), toolbar.locator(".ad-authoring-more-actions > summary")];
      const initial = await Promise.all(actions.map(action => action.boundingBox()));
      expect(initial.every(Boolean)).toBe(true);
      const observations = [];
      state.validationMode = "valid";
      await openAdvancedDetails(page);
      await page.getByRole("button", { name: "Validate saved revision", exact: true }).click();
      const saveStatus = page.locator(".ad-draft-context .wf-editor-save-status");
      const diagnostics = page.locator(".ad-draft-context").getByRole("button", { name: "View draft diagnostics", exact: true });
      await expect(saveStatus).toHaveText("Saved");
      await expect(saveStatus.locator("svg.lucide-check")).toBeVisible();
      await expect(diagnostics).toBeVisible();
      await expect(diagnostics).toHaveText("Diagnostics");
      await page.locator("details.ad-authoring-advanced > summary").click();
      await expect(diagnostics).toBeVisible();
      observations.push({ state: "validated", boxes: await Promise.all(actions.map(action => action.boundingBox())) });
      await diagnostics.focus();
      await expect(diagnostics).toBeFocused();
      await page.screenshot({ path: testInfo.outputPath("validated-toolbar.png"), fullPage: true });
      let releaseSave!: () => void;
      const savePending = new Promise<void>(resolve => { releaseSave = resolve; });
      const savePath = "**/design/activities/drafts/activity-draft-browser";
      const failSave = async (route: Route) => {
        if (route.request().method() !== "PUT") return route.fallback();
        await savePending;
        await route.fulfill({ status: 503, contentType: "application/json", body: JSON.stringify({ title: "Save unavailable" }) });
      };
      await page.route(savePath, failSave);
      await openAdvancedDetails(page);
      await page.getByRole("textbox", { name: /Draft label/ }).fill("Geometry draft");
      await page.locator("details.ad-authoring-advanced > summary").click();
      await expect(saveStatus).toHaveText(/Saving( queued)?/);
      await expect(saveStatus.locator("svg.lucide-check")).toHaveCount(0);
      await expect(saveStatus.locator("svg.lucide-loader-circle")).toBeVisible();
      observations.push({ state: "queued-or-saving", boxes: await Promise.all(actions.map(action => action.boundingBox())) });
      await expect(saveStatus).toHaveText(/Saving( queued)?/);
      observations.push({ state: "saving", boxes: await Promise.all(actions.map(action => action.boundingBox())) });
      releaseSave();
      await expect(saveStatus).toHaveText("Save failed");
      await expect(saveStatus.locator("svg.lucide-check")).toHaveCount(0);
      await expect(saveStatus).toHaveAttribute("data-attention", "true");
      await expect(saveStatus.locator("svg")).toBeVisible();
      await expect(page.locator(".ad-save-state[role='alert']")).toContainText(/local work is preserved/i);
      observations.push({ state: "save-failed", boxes: await Promise.all(actions.map(action => action.boundingBox())) });
      await page.unroute(savePath, failSave);
      await actions[0].click();
      await expectSavedRevision(page, 2);
      await expect(saveStatus).toHaveText("Saved");
      await expect(saveStatus.locator("svg.lucide-check")).toBeVisible();
      observations.push({ state: "saved", boxes: await Promise.all(actions.map(action => action.boundingBox())) });

      const preflightPath = /\/design\/activities\/drafts\/[^/]+\/publication-preflight$/;
      let releaseFailure!: () => void;
      const failurePending = new Promise<void>(resolve => { releaseFailure = resolve; });
      const failPreflight = async (route: Route) => {
        await failurePending;
        await route.fulfill({ status: 503, contentType: "application/json", body: JSON.stringify({ title: "Preflight unavailable" }) });
      };
      await page.route(preflightPath, failPreflight);
      await actions[1].click();
      const dialog = page.getByRole("dialog", { name: "Review & publish" });
      await expect(dialog).toBeVisible();
      observations.push({ state: "preparing", boxes: await Promise.all(actions.map(action => action.boundingBox())) });
      releaseFailure();
      await expect(dialog.getByRole("alert")).toContainText("Publication preflight could not be confirmed");
      await dialog.getByRole("button", { name: "Close publication review" }).click();
      await expect(toolbar.getByRole("alert")).toContainText("Publication preflight could not be confirmed");
      observations.push({ state: "failed", boxes: await Promise.all(actions.map(action => action.boundingBox())) });
      await page.unroute(preflightPath, failPreflight);
      await actions[1].click();
      await dialog.getByRole("button", { name: "Prepare publication", exact: true }).click();
      await expect(dialog.getByRole("button", { name: "Publish 1.0.0", exact: true })).toBeVisible();
      await dialog.getByRole("button", { name: "Close publication review" }).click();
      await expect(actions[1]).toHaveText("Review & publish");
      await expect(toolbar.getByRole("status")).toBeVisible();
      observations.push({ state: "review", boxes: await Promise.all(actions.map(action => action.boundingBox())) });
      await page.screenshot({ path: testInfo.outputPath("activity-authoring-toolbar.png"), fullPage: true });
      await testInfo.attach("activity-publication-geometry", { body: JSON.stringify({ initial, observations }), contentType: "application/json" });
      expect(state.publicationWrites).toBe(0);
      for (const action of actions) await expect(action).toBeVisible();
      for (const { boxes } of observations) for (let index = 0; index < boxes.length; index++) {
        expect(boxes[index]).not.toBeNull();
        expect(boxes[index]!.x).toBeGreaterThanOrEqual(0);
        expect(boxes[index]!.x + boxes[index]!.width).toBeLessThanOrEqual(width);
        expect(Math.abs(boxes[index]!.x - initial[index]!.x)).toBeLessThanOrEqual(1);
        expect(Math.abs(boxes[index]!.y - initial[index]!.y)).toBeLessThanOrEqual(1);
      }
      if (width === 320 || width === 2048) {
        state.validationMode = "invalid";
        await openAdvancedDetails(page);
        await page.getByRole("button", { name: "Validate saved revision", exact: true }).click();
        const errors = page.locator(".ad-draft-context").getByRole("button", { name: /View \d+ draft errors?/ });
        await expect(errors).toBeVisible();
        await expect(errors).toContainText(/errors?/);
        await page.locator("details.ad-authoring-advanced > summary").click();
        await page.screenshot({ path: testInfo.outputPath("invalid-toolbar.png"), fullPage: true });
        await errors.focus();
        await page.keyboard.press("Enter");
        await expect(page.locator(".ad-diagnostics-panel > details")).toHaveAttribute("open");
        await expect(page.locator(".ad-diagnostics-panel .ad-diagnostic-item").first()).toBeFocused();
      }
    });
  }
}

test("Activity Definition publication keeps first and later recommendation semantics while preserving exact versions", async ({ page }) => {
  const state = await mockActivityDefinitionAuthoring(page);
  await createBrowserActivity(page);
  const publicationDialog = page.getByRole("dialog", { name: "Review & publish" });
  const changesRegion = publicationDialog.getByRole("region", { name: "Changes", exact: true });
  const summarizedVersion = publicationDialog.locator("dt").filter({ hasText: /^Version$/ }).locator("+ dd");

  await page.getByRole("button", { name: "Review & publish" }).click();
  await expect(page.getByText("First publication", { exact: true })).toBeVisible();
  await expect(page.getByText("No published baseline exists", { exact: true })).toBeVisible();
  await expect(changesRegion).not.toBeVisible();
  await expect(summarizedVersion).toHaveText("1.0.0");
  await expect(page.getByRole("button", { name: "Publish 1.0.0", exact: true })).toBeVisible();
  await page.getByText("Review initial activity contents", { exact: true }).click();
  await expect(changesRegion).toBeVisible();
  await changesRegion.getByRole("button", { name: "Show exact values", exact: true }).first().click();
  await expect(page.getByText("Protected value redacted")).toBeVisible();
  await expect(page.getByText("raw-protected-provider-value")).toHaveCount(0);
  const firstVersion = await openPublicationVersion(publicationDialog);
  await firstVersion.fill("2.0.0");
  await expect(summarizedVersion).toHaveText("2.0.0");
  await firstVersion.fill("");
  await expect(summarizedVersion).toHaveText("Not selected");
  await firstVersion.fill("2.0.0");
  await page.getByRole("button", { name: "Publish 2.0.0" }).click();
  await expect(publicationDialog).not.toBeVisible();
  const firstPublicationToast = page.getByRole("group", { name: "Published Browser graph activity 2.0.0" });
  await expect(firstPublicationToast).toBeVisible();
  await expect(firstPublicationToast.getByRole("button", { name: "View version" })).toBeVisible();
  await expect(page.locator(".ad-draft-context")).toContainText("2.0.0");
  const moreActions = page.getByRole("button", { name: "More activity actions", exact: true });
  await expect(moreActions).toBeFocused();
  await expect(page.locator(".ad-publication-toolbar")).toHaveCount(0);
  await expect(page.locator(".ad-save-state.is-published")).toHaveCount(0);
  await expect(page.getByRole("button", { name: "Review & publish", exact: true })).toHaveCount(0);
  await expect(page.getByRole("button", { name: "View publication", exact: true })).toHaveCount(0);
  expect(state.recommendedVersionId).toBe("published-version-1");

  await firstPublicationToast.getByRole("button", { name: "View version" }).click();
  await expect(page).toHaveURL(/definition=activity-def-browser.*section=versions.*version=published-version-1/);
  await expect(page.getByRole("button", { name: "Edit this version", exact: true })).toBeEnabled();
  await page.getByRole("button", { name: "Edit this version", exact: true }).click();
  await expect(page).toHaveURL(/definition=activity-def-browser.*section=editor.*version=published-version-1/);
  expect(state.draftCreationRequests).toHaveLength(0);
  await page.getByRole("tablist", { name: "Activity Definition authoring views" }).getByRole("tab", { name: /^Inputs/ }).click();
  await page.getByRole("button", { name: "Add input", exact: true }).click();
  await page.getByRole("textbox", { name: "Input name", exact: true }).fill("Follow up note");
  await page.getByRole("button", { name: "Add input", exact: true }).last().click();
  await expect(page).toHaveURL(/definition=activity-def-browser.*section=editor.*draft=activity-draft-browser-follow-up/);
  await expectSavedRevision(page, 2);
  expect(state.draftCreationRequests).toEqual([{ sourceVersionId: "published-version-1", presentationLabel: null }]);

  await page.getByRole("button", { name: "Review & publish" }).click();
  await expect(page.getByText("Compared with latest published version")).toBeVisible();
  await expect(summarizedVersion).toHaveText("2.1.0");
  await publicationDialog.getByRole("button", { name: "Changes", exact: true }).click();
  await expect(changesRegion).toBeVisible();
  const nextVersion = await openPublicationVersion(publicationDialog);
  await expect(nextVersion).toHaveValue("2.1.0");
  await nextVersion.fill("3.4.5");
  await expect(summarizedVersion).toHaveText("3.4.5");
  await page.getByRole("button", { name: "Publish 3.4.5" }).click();
  await expect(publicationDialog).not.toBeVisible();
  const laterPublicationToast = page.getByRole("group", { name: "Published Browser graph activity 3.4.5" });
  await expect(laterPublicationToast).toBeVisible();
  await expect(page.locator(".ad-draft-context")).toContainText("3.4.5");
  await expect(page.locator(".ad-publication-toolbar")).toHaveCount(0);
  await expect(page.locator(".ad-save-state.is-published")).toHaveCount(0);
  await expect(page.getByRole("button", { name: "View publication", exact: true })).toHaveCount(0);
  expect(state.recommendedVersionId).toBe("published-version-1");
  expect(state.requestedVersions).toEqual(["2.0.0", "3.4.5"]);
  expect(state.publicationWrites).toBe(2);
  expect(state.proposalApplies).toBe(0);
  expect(state.publishedDraftIds).toEqual(["activity-draft-browser", "activity-draft-browser-follow-up"]);

  await laterPublicationToast.getByRole("button", { name: "Dismiss notification" }).click();
  await expect(laterPublicationToast).toHaveCount(0);
  await moreActions.click();
  const history = page.locator(".ad-authoring-history");
  await history.locator("summary").click();
  await history.getByRole("button", { name: "Versions", exact: true }).click();
  await expect(page.getByRole("tab", { name: "Versions", exact: true })).toHaveAttribute("aria-selected", "true");
});

async function openPublicationVersion(dialog: Locator) {
  await dialog.getByRole("button", { name: "Version", exact: true }).click();
  return dialog.getByRole("textbox", { name: "Publication version" });
}

test("reusable activity Run Overview stays readable with keyboard disclosures at inspector width", async ({ page }, testInfo) => {
  const journey = await mockReusableBoundaryJourney(page);
  await page.setViewportSize({ width: 360, height: 900 });
  await page.goto("/?mode=reusable-boundary");

  const recommended = page.getByRole("treeitem", { name: /Published browser activity.*2\.0\.0/ });
  await expect(recommended).toBeVisible();
  await recommended.focus();
  await page.keyboard.press("Enter");
  await expect(page.getByText("Draft saved and reloaded")).toBeVisible();
  await page.getByRole("button", { name: /Published browser activity exact version 2\.0\.0/ }).click();
  await page.getByRole("button", { name: "Dispatch workflow" }).click();
  await expect(page.getByText("One Run · workflow-execution-1")).toBeVisible();

  const runDetails = page.getByRole("complementary", { name: "Run details" });
  const overview = runDetails.locator(".wf-activity-overview");
  await expect(overview).toContainText("Published browser activity");
  await expect(overview).toContainText("Completed");
  await expect(runDetails).toContainText("No runtime outcomes were recorded for this execution.");
  await expect(runDetails.locator('[aria-label="Activity incidents"]')).toHaveCount(0);
  const overviewPanel = runDetails.locator(".wf-activity-inspection-tab-panel:not([hidden])");
  await overviewPanel.evaluate(panel => {
    const width = Math.min(320, panel.parentElement?.clientWidth ?? 320);
    (panel as HTMLElement).style.width = `${width}px`;
    (panel as HTMLElement).style.maxWidth = `${width}px`;
    (panel as HTMLElement).style.boxSizing = "border-box";
  });
  const overviewWidth = await overviewPanel.evaluate(panel => ({ client: panel.clientWidth, scroll: panel.scrollWidth }));
  expect(overviewWidth.scroll).toBeLessThanOrEqual(overviewWidth.client + 1);
  const overviewScreenshot = await page.screenshot({ path: "test-results/run-activity-overview-360.png", fullPage: false });
  await testInfo.attach("run-activity-overview-360", { body: overviewScreenshot, contentType: "image/png" });

  const executionDetails = runDetails.locator("details.wf-activity-execution-details");
  await executionDetails.locator("summary").focus();
  await page.keyboard.press("Enter");
  await expect(executionDetails).toHaveAttribute("open", "");
  await expect(executionDetails).toContainText("Activity Execution ID");
  const evidenceTabs = runDetails.getByRole("tablist", { name: "Activity execution details" });
  await evidenceTabs.getByRole("tab", { name: "Inputs", exact: true }).click();
  await evidenceTabs.getByRole("tab", { name: "Overview", exact: true }).click();
  await expect(executionDetails).toHaveAttribute("open", "");

  const boundaryDetails = runDetails.locator(".wf-activity-boundary-details > details");
  await boundaryDetails.locator("summary").focus();
  await page.keyboard.press("Enter");
  await expect(boundaryDetails).toHaveAttribute("open", "");
  const internals = runDetails.getByRole("region", { name: "Activity internals" });
  await expect(internals).toBeVisible();
  const technical = internals.locator("details.wf-boundary-technical");
  await technical.locator("summary").focus();
  await page.keyboard.press("Enter");
  await expect(technical).toHaveAttribute("open", "");
  await expect(technical.getByText("activity-def-browser", { exact: true })).toBeVisible();
  await internals.getByRole("tab", { name: "Steps", exact: true }).focus();
  await page.keyboard.press("End");
  const definitionTab = internals.getByRole("tab", { name: "Definition", exact: true });
  await expect(definitionTab).toBeFocused();
  await expect(internals.getByRole("tabpanel", { name: "Definition", exact: true })).toBeVisible();
  await definitionTab.scrollIntoViewIfNeeded();
  await page.screenshot({ path: testInfo.outputPath("activity-boundary-tabs.png") });
  await expect(internals.getByRole("link", { name: "View activity definition" })).toBeVisible();

  const technicalWidth = await technical.evaluate(element => ({ client: element.clientWidth, scroll: element.scrollWidth }));
  expect(technicalWidth.scroll).toBeLessThanOrEqual(technicalWidth.client + 1);
  expect(journey.dispatchWrites).toBe(1);
});

test("published recommendation is placed exactly, dispatched once, and inspected as one reusable boundary", async ({ page }) => {
  const state = await mockActivityDefinitionAuthoring(page);
  await createBrowserActivity(page);

  await expect(page.locator("[data-graph-root-location]")).toContainText("Sequence");
  state.validationMode = "valid";
  await page.getByRole("button", { name: "Validate saved revision" }).click();
  await page.locator(".ad-diagnostics-panel > details > summary").click();
  await expect(page.getByText("Valid draft")).toBeVisible();
  await page.getByRole("button", { name: "Review & publish" }).click();
  const version = await openPublicationVersion(page.getByRole("dialog", { name: "Review & publish" }));
  await version.fill("2.0.0");
  await page.getByRole("button", { name: "Publish 2.0.0" }).click();
  await expect(page.getByRole("group", { name: "Published Browser graph activity 2.0.0" })).toBeVisible();
  expect(state.recommendedVersionId).toBe("published-version-1");

  const journey = await mockReusableBoundaryJourney(page);
  await page.setViewportSize({ width: 360, height: 900 });
  await page.goto("/?mode=reusable-boundary");

  const recommended = page.getByRole("treeitem", { name: /Published browser activity.*2\.0\.0/ });
  await expect(recommended).toBeVisible();
  await expect(page.getByText("v10.0.0")).toHaveCount(0);
  await expect(page.getByRole("combobox", { name: /version/i })).toHaveCount(0);
  await recommended.focus();
  await page.keyboard.press("Enter");

  await expect(page.getByText("Draft saved and reloaded")).toBeVisible();
  expect(journey.draftWrites).toBe(1);
  expect(journey.draftReads).toBe(1);
  expect(journey.submittedRoot).toEqual({
    nodeId: "invoice-boundary",
    activityVersionId: "published-version-1",
    inputs: [],
    outputs: [],
    structure: null
  });
  expect(JSON.stringify(journey.submittedRoot)).not.toContain("activityDefinition");
  await expect(page.getByRole("button", { name: /Published browser activity exact version 2\.0\.0/ })).toBeVisible();
  await expect(page.locator(".wf-node-version")).toHaveCount(0);
  const inspector = page.getByRole("complementary", { name: "Activity inspector" });
  await expect(inspector).toContainText("activity-def-browser");
  await expect(inspector).toContainText("published-version-1");
  await expect(inspector).toContainText("elsa.activity-graph");
  await expect(inspector).toContainText("Active");

  await page.getByRole("button", { name: "Dispatch workflow" }).click();
  await expect(page.getByText("One Run · workflow-execution-1")).toBeVisible();
  expect(journey.dispatchWrites).toBe(1);
  const runDetails = page.getByRole("complementary", { name: "Run details" });
  const overview = runDetails.locator(".wf-activity-overview");
  await expect(overview).toContainText("Published browser activity");
  await expect(overview).toContainText("Completed");
  const evidenceTabs = runDetails.getByRole("tablist", { name: "Activity execution details" });
  for (const tab of ["Inputs", "Outputs"]) {
    await evidenceTabs.getByRole("tab", { name: tab, exact: true }).click();
    await expect(runDetails.getByRole("heading", { name: tab, exact: true })).toBeVisible();
  }
  await evidenceTabs.getByRole("tab", { name: "Overview", exact: true }).click();
  await expect(runDetails.getByRole("heading", { name: "Outcomes", exact: true })).toBeVisible();
  const boundaryDetails = runDetails.locator(".wf-activity-boundary-details > details");
  await expect(boundaryDetails).toBeVisible();
  await expect(boundaryDetails).not.toHaveAttribute("open");
  await expect(runDetails.getByRole("region", { name: "Activity internals" })).toHaveCount(0);
  expect(journey.boundaryLayoutReads).toBe(0);
  expect(journey.descendantReads).toBe(0);
  await boundaryDetails.locator("summary").click();
  const internals = runDetails.getByRole("region", { name: "Activity internals" });
  await expect(internals).toBeVisible();
  await expect(internals.getByRole("tablist", { name: "Activity details" })).toBeVisible();
  await expect(internals.getByRole("tab", { name: "Steps" })).toHaveAttribute("aria-selected", "true");
  await expect(internals.getByRole("tab", { name: "Definition" })).toHaveAttribute("aria-selected", "false");
  await expect(internals.getByRole("link", { name: "View activity definition" })).toBeVisible();
  const technical = internals.locator("details.wf-boundary-technical");
  await expect(technical).toBeVisible();
  await expect(technical).not.toHaveAttribute("open");
  await expect(technical.getByText("Definition ID", { exact: true })).toBeHidden();
  await expect(technical.getByText("activity-def-browser", { exact: true })).toBeHidden();
  await technical.locator("summary").click();
  await expect.poll(() => journey.boundaryLayoutReads).toBe(1);
  await expect.poll(() => journey.descendantReads).toBe(1);
  await expect(internals.getByRole("tree", { name: "Activity steps" })).toBeVisible();
  await expect(internals.getByRole("button", { name: "Refresh activity steps" })).toContainText("Refresh");
  const announcement = internals.locator(".wf-boundary-announcement");
  await expect(announcement).toHaveAttribute("aria-live", "polite");
  const announcementStyle = await announcement.evaluate(element => {
    const style = getComputedStyle(element);
    return {
      width: style.width,
      height: style.height,
      overflow: style.overflow,
      clipPath: style.clipPath
    };
  });
  expect(announcementStyle).toEqual({ width: "1px", height: "1px", overflow: "hidden", clipPath: "inset(50%)" });
  expect(await internals.evaluate(element => getComputedStyle(element).position)).toBe("relative");
  const announcementDocumentHeightDelta = await announcement.evaluate(element => {
    const root = document.documentElement;
    const documentHeight = root.scrollHeight;
    const originalDisplay = element.style.display;
    element.style.display = "none";
    const heightWithoutAnnouncement = root.scrollHeight;
    element.style.display = originalDisplay;
    return documentHeight - heightWithoutAnnouncement;
  });
  expect(announcementDocumentHeightDelta).toBe(0);
  await expect(internals.getByRole("treeitem").filter({ hasText: "Write Line" })).toHaveCount(2);
  await expect(internals.getByRole("treeitem").filter({ hasText: "descendant-execution-1" })).toHaveCount(0);
  await expect(internals.getByText("Saved activity layout", { exact: true })).toHaveCount(0);

  const longLabel = "Long Unusually Long Activity Name With Many Words And Compound Segments";
  const longRow = internals.getByRole("treeitem").filter({ hasText: longLabel });
  await expect(longRow).toContainText("1234567890");
  await expect(longRow).toContainText("987654321");
  await internals.evaluate(element => {
    const inspector = element as HTMLElement;
    inspector.style.width = "320px";
    inspector.style.maxWidth = "320px";
    inspector.style.boxSizing = "border-box";
  });
  const rowGeometry = await internals.evaluate(element => {
    const inspector = element as HTMLElement;
    const viewport = inspector.querySelector<HTMLElement>(".wf-boundary-hierarchy-viewport")!;
    const spacer = viewport.querySelector<HTMLElement>(".wf-boundary-hierarchy-spacer")!;
    const rows = [...spacer.querySelectorAll<HTMLElement>(".wf-boundary-hierarchy-row")];
    return {
      inspectorWidth: inspector.getBoundingClientRect().width,
      spacerHeight: Number.parseFloat(spacer.style.height),
      viewportHeight: viewport.getBoundingClientRect().height,
      rowHeights: rows.map(row => row.getBoundingClientRect().height),
      rowTops: rows.map(row => row.getBoundingClientRect().top),
      overlappingRows: rows.filter(row => {
        const identity = row.querySelector(".wf-boundary-hierarchy-identity")!.getBoundingClientRect();
        const state = row.querySelector(".wf-boundary-hierarchy-state")!.getBoundingClientRect();
        return identity.right > state.left + 1;
      }).length
    };
  });
  expect(rowGeometry.inspectorWidth).toBe(320);
  expect(rowGeometry.spacerHeight).toBe(rowGeometry.rowHeights.length * 88);
  expect(rowGeometry.rowHeights.every(height => height === 88)).toBe(true);
  expect(rowGeometry.rowTops.slice(1).every((top, index) => top - rowGeometry.rowTops[index]! === 88)).toBe(true);
  expect(rowGeometry.overlappingRows).toBe(0);
  // Return to the responsive inspector after exercising the fixed-width stress case.
  await internals.evaluate(element => {
    for (const property of ["width", "max-width", "box-sizing"]) (element as HTMLElement).style.removeProperty(property);
  });
  await longRow.focus();
  await page.keyboard.press("ArrowDown");
  await expect(internals.getByRole("treeitem").filter({ hasText: "Removed Activity" })).toBeFocused();

  await internals.getByRole("tab", { name: "Definition" }).click();
  await expect(internals).toContainText("Saved activity layout");
  await expect(internals).toContainText("workflow-source-1");
  await internals.getByRole("tab", { name: "Steps" }).click();
  await expectBoundarySnapshotSequence(internals, 5);
  await expect(technical).toContainText("activity-def-browser");
  await expect(technical).toContainText("published-version-1");
  await expect(technical).toContainText("Descendant aggregate");

  const descendant = internals.getByRole("treeitem").filter({ hasText: "Cancelling" });
  await expect(descendant).toContainText("Write Line");
  await descendant.click();
  const selectedStep = internals.getByRole("region", { name: "Selected activity step" });
  await expect(selectedStep).toContainText("Write Line");
  await expect(selectedStep).toContainText("Cancellation is still finishing.");
  await expect(selectedStep).toContainText("Cancellation cleanup is still running.");
  await expect(selectedStep).not.toContainText("descendant-execution-1");
  await expect(selectedStep).toContainText("Captured");
  await expect(selectedStep).toContainText("Redacted");
  await expect(selectedStep).toContainText("Not captured");
  await expect(selectedStep).toContainText("Capture failed");
  await expect(selectedStep).toContainText("Payload reference");
  await expect(selectedStep.getByRole("button", { name: /Reveal|Download/ })).toHaveCount(0);
  await expect(technical).not.toHaveAttribute("open");
  await expectBoundarySnapshotSequence(internals, 5);
  await expect(technical).toContainText("descendant-execution-1");
  await expect(technical).toContainText("bookmark-attempt-2");
  await expect(technical).toContainText("incident-attempt-2");

  await technical.getByRole("button", { name: /Previous attempt/ }).click();
  const faultedStep = internals.getByRole("region", { name: "Selected activity step" });
  await expect(faultedStep).toContainText("Write Line");
  await expect(faultedStep).toContainText("Original fault remains inspectable after retry.");
  await expect(faultedStep).toContainText("Faulted");
  await expect(faultedStep.getByRole("button", { name: /Reveal|Download/ })).toHaveCount(0);

  const historicalLoop = internals.getByRole("treeitem").filter({ hasText: "Removed Activity" });
  await expect(historicalLoop).toBeVisible();
  await historicalLoop.click();
  await expect(internals.getByRole("alert")).toContainText("Selected step detail is unavailable");

  const nestedBoundary = internals.getByRole("treeitem").filter({ hasText: "Nested Evaluator" });
  await nestedBoundary.getByRole("button", { name: "View steps" }).click();
  const path = internals.getByRole("navigation", { name: "Activity boundary path" });
  await expect(path).toContainText("Published browser activity");
  await expect(path).toContainText("Nested Evaluator");
  await expect(path).not.toContainText("boundary-execution-1");
  await expect(path).not.toContainText("nested-boundary-execution-1");
  await expect(path).toContainText("Completed");
  await expect(internals.getByRole("treeitem").filter({ hasText: "Write Line" })).toBeVisible();
  await expectBoundarySnapshotSequence(internals, 6);
  const singleRowViewport = await internals.evaluate(element => {
    const viewport = element.querySelector<HTMLElement>(".wf-boundary-hierarchy-viewport")!;
    return {
      rowCount: viewport.querySelectorAll(".wf-boundary-hierarchy-row").length,
      clientHeight: viewport.clientHeight,
      scrollHeight: viewport.scrollHeight
    };
  });
  expect(singleRowViewport.rowCount).toBe(1);
  expect(singleRowViewport.clientHeight).toBe(88);
  expect(singleRowViewport.scrollHeight).toBeLessThanOrEqual(singleRowViewport.clientHeight);

  await path.getByRole("button", { name: "Published browser activity" }).click();
  await expectBoundarySnapshotSequence(internals, 5);
  await expect(internals.getByRole("treeitem").filter({ hasText: "Removed Activity" })).toBeVisible();

  await internals.getByRole("button", { name: "Load more steps" }).click();
  await expect(internals).toContainText("out of date");
  await expectBoundarySnapshotSequence(internals, 5);
  await expect(internals.getByRole("treeitem").filter({ hasText: "Removed Activity" })).toBeVisible();
  await internals.getByRole("button", { name: "Refresh steps" }).click();
  await expectBoundarySnapshotSequence(internals, 6);

  await internals.getByRole("button", { name: "Load more steps" }).click();
  await expect(internals).toContainText("out of date");
  await expectBoundarySnapshotSequence(internals, 6);
  await internals.getByRole("button", { name: "Refresh steps" }).click();
  await expectBoundarySnapshotSequence(internals, 7);

  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  expect(overflow).toBeLessThanOrEqual(0);
});

async function expectBoundarySnapshotSequence(scope: import("@playwright/test").Locator, sequence: number) {
  const technical = scope.locator("details.wf-boundary-technical");
  if (await technical.getAttribute("open") === null) await technical.locator("summary").click();
  await expect(
    technical.locator("dt").filter({ hasText: "Snapshot through sequence" }).locator("xpath=following-sibling::dd[1]")
  ).toHaveText(String(sequence));
}

test("Activity Definition publication reconciles an ambiguous response without duplicate writes", async ({ page }) => {
  const state = await mockActivityDefinitionAuthoring(page);
  state.publishMode = "ambiguous";
  await createBrowserActivity(page);

  await page.getByRole("button", { name: "Review & publish" }).click();
  const publicationDialog = page.getByRole("dialog", { name: "Review & publish" });
  await openPublicationVersion(publicationDialog);
  await expect(publicationDialog.getByText("Minimum valid version: 1.0.0")).toBeVisible();
  await page.getByRole("button", { name: "Publish 1.0.0" }).click();
  await expect(publicationDialog).not.toBeVisible();
  await expect(page.getByRole("group", { name: "Published Browser graph activity 1.0.0" })).toBeVisible();
  await expect(page.getByRole("button", { name: "More activity actions", exact: true })).toBeFocused();
  await expect(page.locator(".ad-publication-toolbar")).toHaveCount(0);
  expect(state.publicationWrites).toBe(1);
  expect(state.receiptLookups).toBe(1);
});

test("Activity Definition publication stays open and recoverable when its outcome is unknown", async ({ page }) => {
  const state = await mockActivityDefinitionAuthoring(page);
  state.publishMode = "unknown";
  await createBrowserActivity(page);

  await page.getByRole("button", { name: "Review & publish" }).click();
  const publicationDialog = page.getByRole("dialog", { name: "Review & publish" });
  await openPublicationVersion(publicationDialog);
  await page.getByRole("button", { name: "Publish 1.0.0" }).click();
  await expect(publicationDialog).toBeVisible();
  await expect(publicationDialog.getByRole("button", { name: "Reconcile authoritative status" })).toBeVisible();
  await expect(page.getByRole("group", { name: /Published .* 1\.0\.0/ })).toHaveCount(0);
  expect(state.appliedPublications).toBe(0);

  await publicationDialog.getByRole("button", { name: "Reconcile authoritative status" }).click();
  await expect(publicationDialog).toBeVisible();
  await expect(page.getByRole("button", { name: "View publication" })).toHaveCount(0);
  expect(state.publicationWrites).toBe(1);
});

test("Activity Definition publication blocks invalid preflight and reopens stale head review without writes", async ({ page }) => {
  const state = await mockActivityDefinitionAuthoring(page);
  await createBrowserActivity(page);
  state.preflightMode = "invalid";

  await page.getByRole("button", { name: "Review & publish" }).click();
  await expect(page.getByRole("heading", { name: "Resolve these issues before publishing", exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Publish 1.0.0" })).toBeDisabled();
  expect(state.publicationWrites).toBe(0);

  state.preflightMode = "valid";
  state.publishMode = "stale";
  await page.getByRole("button", { name: "Check again" }).click();
  const readiness = page.getByRole("dialog", { name: "Review & publish" }).locator("dt").filter({ hasText: /^Readiness$/ }).locator("+ dd");
  await expect(readiness).toBeVisible();
  await expect(readiness).toHaveText("Ready to publish");
  await page.getByRole("button", { name: "Publish 1.0.0" }).click();
  await expect(page.getByText("reopened preflight without publishing", { exact: false })).toBeVisible();
  expect(state.publicationWrites).toBe(1);
  expect(state.appliedPublications).toBe(0);
});

async function mockActivityDefinitions(page: Page, collectionHandler?: Parameters<Page["route"]>[1]) {
  await page.route("**/capabilities", route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(capabilities()) }));
  await page.route(/\/design\/activities\/definitions\?.*/, collectionHandler ?? (route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(collectionPage()) })));
  await page.route("**/design/activities/definitions/definition-1", route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(definition()) }));
  await page.route(/\/design\/activities\/definitions\/definition-1\/drafts\?.*/, route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(pageOf([{ ...draft(), actions: [{ action: "edit-draft", allowed: true }] }])) }));
  await page.route(/\/design\/activities\/definitions\/definition-1\/versions\?.*/, route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(pageOf([version()])) }));
  await page.route("**/design/activities/drafts/draft-1", route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(draftDetail()) }));
}

function capabilities() {
  return { capabilities: [{ id: "elsa.api.activity-design", contractVersion: "1", links: [
    { rel: "activity-definitions", href: "design/activities/definitions" },
    { rel: "activity-definition", href: "design/activities/definitions/{definitionId}", templated: true },
    { rel: "activity-definition-restore", href: "design/activities/definitions/{definitionId}/restore", templated: true },
    { rel: "activity-definition-drafts", href: "design/activities/definitions/{definitionId}/drafts", templated: true },
    { rel: "activity-definition-draft", href: "design/activities/drafts/{draftId}", templated: true },
    { rel: "activity-definition-versions", href: "design/activities/definitions/{definitionId}/versions", templated: true },
    { rel: "activity-definition-version", href: "design/activities/versions/{versionId}", templated: true },
    { rel: "activity-version-export", href: "design/activities/versions/{versionId}/export", templated: true }
  ] }] };
}

function collectionPage() { return pageOf([definition()]); }
function pageOf(items: unknown[]) { return { items, count: items.length, totalCount: items.length, hasMore: false, continuation: null, snapshot: { snapshotId: "snapshot-browser", asOf: "2026-07-17T10:00:00Z" } }; }
function definition() { return { definition: { definitionId: "definition-1", activityTypeKey: "Contoso.InvoiceEvaluator", tenantId: null, category: "Finance", displayName: "Invoice evaluator", description: "Evaluates invoice policy.", contentAuthority: { kind: "Design", authorityKey: "elsa.activity-design", sourceId: null }, forkedFrom: null, headVersionId: "version-1", recommendedVersionId: "version-1" }, lifecycle: { draftCount: 1, versionCount: 1, head: { versionId: "version-1", version: "1.0.0", lifecycle: "Active", providerKey: "visual-graph", providerSchemaVersion: "1" }, recommendation: { versionId: "version-1", version: "1.0.0", lifecycle: "Active", providerKey: "visual-graph", providerSchemaVersion: "1" } }, actions: [], updatedAt: "2026-07-17T10:00:00Z" }; }
function draft() { return { draft: { draftId: "draft-1", definitionId: "definition-1", revision: 3, sourceVersionId: "version-1", status: "Active", providerKey: "visual-graph", providerSchemaVersion: "1", updatedAt: "2026-07-17T10:00:00Z", presentationLabel: null }, actions: [] }; }
function draftDetail() { return { draftId: "draft-1", definitionId: "definition-1", tenantId: null, revision: 3, sourceVersionId: "version-1", status: "Active", contract: { contractSchemaVersion: "1", inputs: [], outputs: [], outcomes: [] }, provider: { providerKey: "visual-graph", schemaVersion: "1", manifestFingerprint: "fingerprint", payload: {} }, layout: [], validation: null, createdAt: "2026-07-17T09:00:00Z", updatedAt: "2026-07-17T10:00:00Z", presentationLabel: null }; }
function version() { return { version: { versionId: "version-1", definitionId: "definition-1", version: "1.0.0", lifecycle: "Active", publishedAt: "2026-07-17T09:00:00Z" }, providerKey: "visual-graph", providerSchemaVersion: "1", isRecommended: true, actions: [] }; }

async function mockActivityDraftManagement(page: Page, options: { sourceOwned?: boolean } = {}) {
  const draftRequests: unknown[] = [];
  const sourceVersion = sourceVersionDetail(options.sourceOwned);
  const managedDefinition = {
    definition: {
      ...definition().definition,
      contentAuthority: options.sourceOwned
        ? { kind: "ProviderSource", authorityKey: "contoso.catalog", sourceId: "invoice-source" }
        : { kind: "Design", authorityKey: "elsa.activity-design", sourceId: null }
    },
    lifecycle: {
      ...definition().lifecycle,
      draftCount: options.sourceOwned ? 0 : 3,
      head: { ...definition().lifecycle.head, providerKey: "elsa.activity-graph" },
      recommendation: { ...definition().lifecycle.recommendation, providerKey: "elsa.activity-graph" }
    },
    actions: options.sourceOwned
      ? [{ action: "fork-definition", allowed: false, unavailableCode: "activity.action.forbidden" }]
      : [{ action: "create-draft", allowed: true }],
    updatedAt: definition().updatedAt
  };
  const managedVersion = {
    version: { versionId: "version-1", definitionId: "definition-1", version: "1.0.0", lifecycle: "Active", publishedAt: "2026-07-17T09:00:00Z" },
    providerKey: "elsa.activity-graph",
    providerSchemaVersion: "1",
    isRecommended: true,
    actions: [{
      action: options.sourceOwned ? "fork-definition" : "clone-draft",
      allowed: !options.sourceOwned,
      unavailableCode: options.sourceOwned ? "activity.action.forbidden" : null
    }]
  };

  await page.route("**/capabilities", route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify({
    capabilities: [{ id: "elsa.api.activity-design", contractVersion: "1", links: [
      { rel: "activity-definitions", href: "design/activities/definitions" },
      { rel: "activity-authoring-capabilities", href: "design/activities/authoring-capabilities" },
      { rel: "activity-definition", href: "design/activities/definitions/{definitionId}", templated: true },
      { rel: "activity-definition-drafts", href: "design/activities/definitions/{definitionId}/drafts", templated: true },
      { rel: "activity-definition-draft", href: "design/activities/drafts/{draftId}", templated: true },
      { rel: "activity-definition-versions", href: "design/activities/definitions/{definitionId}/versions", templated: true },
      { rel: "activity-definition-version", href: "design/activities/versions/{versionId}", templated: true },
      { rel: "activity-version-export", href: "design/activities/versions/{versionId}/export", templated: true }
    ] }]
  }) }));
  await page.route("**/design/activities/definitions/definition-1", route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(managedDefinition) }));
  await page.route(/\/design\/activities\/definitions\/definition-1\/drafts\?.*/, route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify(pageOf(options.sourceOwned ? [] : [
      managedDraft("draft-review-a", "Review"),
      managedDraft("draft-review-b", "Review"),
      managedDraft("draft-unlabeled", null)
    ]))
  }));
  await page.route(/\/design\/activities\/definitions\/definition-1\/versions\?.*/, route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(pageOf([managedVersion])) }));
  await page.route("**/design/activities/authoring-capabilities", route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(browserAuthoringCapabilities()) }));
  await page.route("**/design/activities/versions/version-1", route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(sourceVersion) }));
  await page.route("**/design/activities/drafts/draft-blank", route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(managementDraftDetail("draft-blank", null, null) ) }));
  await page.route("**/design/activities/drafts/draft-clone", route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(managementDraftDetail("draft-clone", "Review", "version-1")) }));
  await page.route("**/design/activities/definitions/definition-1/drafts", async route => {
    const request = route.request().postDataJSON();
    draftRequests.push(request);
    const clone = request.sourceVersionId === "version-1";
    await route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(managementDraftDetail(clone ? "draft-clone" : "draft-blank", clone ? "Review" : null, clone ? "version-1" : null)) });
  });
  return { draftRequests, sourceVersion };
}

function managedDraft(draftId: string, presentationLabel: string | null) {
  return { draft: { draftId, definitionId: "definition-1", revision: 1, sourceVersionId: null, status: "Active", providerKey: "elsa.activity-graph", providerSchemaVersion: "1", updatedAt: "2026-07-17T10:00:00Z", presentationLabel }, actions: [] };
}

function managementDraftDetail(draftId: string, presentationLabel: string | null, sourceVersionId: string | null) {
  return {
    draftId,
    definitionId: "definition-1",
    tenantId: null,
    revision: 1,
    sourceVersionId,
    status: "Active",
    contract: browserContract(),
    provider: { providerKey: "elsa.activity-graph", schemaVersion: "1", manifestFingerprint: "sha256:graph", payload: { rootActivity: { nodeId: "root", activityVersionId: "", inputs: [], outputs: [], structure: null }, variables: [], outputMappings: [] } },
    layout: [],
    validation: null,
    createdAt: "2026-07-17T10:00:00Z",
    updatedAt: "2026-07-17T10:00:00Z",
    presentationLabel
  };
}

function sourceVersionDetail(sourceOwned = false) {
  return {
    definition: {
      ...definition().definition,
      contentAuthority: sourceOwned
        ? { kind: "ProviderSource", authorityKey: "contoso.catalog", sourceId: "invoice-source" }
        : { kind: "Design", authorityKey: "elsa.activity-design", sourceId: null }
    },
    versionId: "version-1",
    version: "1.0.0",
    sourceDraftId: "draft-source",
    sourceVersionId: null,
    contract: browserContract(),
    provider: { providerKey: "elsa.activity-graph", schemaVersion: "1", manifestFingerprint: "sha256:source" },
    lifecycle: "Active",
    publishedAt: "2026-07-17T09:00:00Z"
  };
}

function browserContract() {
  return { contractSchemaVersion: "1", inputs: [], outputs: [], outcomes: [{ referenceKey: "done", name: "Done", isEmitted: true, description: null }] };
}

function browserAuthoringCapabilities() {
  return {
    contractSchemaVersions: ["1"],
    activityTypeKeyRules: { serverGenerated: true, allowsPreCreationOverride: false, immutable: true, prefix: "elsa.user", pattern: "^elsa\\\\.user\\\\..+$", maximumLength: 160, collisionScope: "tenant" },
    providers: [{ providerKey: "elsa.activity-graph", displayName: "Activity Graph", manifestSchemas: [{ schemaVersion: "1", isAuthorable: true, migratableFromSchemaVersions: ["1"] }], requiredOutcomes: [{ referenceKey: "done", name: "Done", isEmitted: true, description: null }] }],
    types: [],
    storageDriverKeys: [],
    snapshotFingerprint: "sha256:browser"
  };
}

async function mockActivityVersionLifecycle(page: Page) {
  const state = {
    headVersionId: "version-2",
    recommendedVersionId: "version-1" as string | null,
    versions: {
      "version-1": { version: "1.0.0", lifecycle: "Active" },
      "version-2": { version: "2.0.0", lifecycle: "Active" }
    } as Record<string, { version: string; lifecycle: "Active" | "Retired" | "Revoked" }>,
    recommendationRequests: [] as unknown[],
    lifecycleRequests: [] as Array<{ action: string; versionId: string; body: unknown }>,
    staleNext: false,
    ambiguousNext: false
  };
  const managementDefinition = () => {
    const reference = (versionId: string) => ({
      versionId,
      version: state.versions[versionId].version,
      lifecycle: state.versions[versionId].lifecycle,
      providerKey: "elsa.activity-graph",
      providerSchemaVersion: "1"
    });
    return {
      ...definition(),
      definition: { ...definition().definition, headVersionId: state.headVersionId, recommendedVersionId: state.recommendedVersionId },
      lifecycle: {
        ...definition().lifecycle,
        versionCount: 2,
        head: reference(state.headVersionId),
        recommendation: state.recommendedVersionId ? reference(state.recommendedVersionId) : null
      }
    };
  };
  const managementVersions = () => Object.entries(state.versions).map(([versionId, current]) => ({
    version: { versionId, definitionId: "definition-1", version: current.version, lifecycle: current.lifecycle, publishedAt: "2026-07-17T09:00:00Z" },
    providerKey: "elsa.activity-graph",
    providerSchemaVersion: "1",
    isRecommended: state.recommendedVersionId === versionId,
    actions: current.lifecycle === "Active"
      ? [
          { action: "set-recommendation", allowed: true },
          { action: "retire-version", allowed: true },
          { action: "revoke-version", allowed: true }
        ]
      : current.lifecycle === "Retired"
        ? [
            { action: "restore-version", allowed: true },
            { action: "revoke-version", allowed: true }
          ]
        : []
  }));

  await page.route("**/capabilities", route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify({
    capabilities: [{ id: "elsa.api.activity-design", contractVersion: "1", links: [
      { rel: "activity-definition", href: "design/activities/definitions/{definitionId}", templated: true },
      { rel: "activity-definition-versions", href: "design/activities/definitions/{definitionId}/versions", templated: true },
      { rel: "activity-definition-version", href: "design/activities/versions/{versionId}", templated: true },
      { rel: "activity-version-export", href: "design/activities/versions/{versionId}/export", templated: true },
      { rel: "activity-definition-recommendation", href: "design/activities/definitions/{definitionId}/recommendation", templated: true }
    ] }]
  }) }));
  await page.route("**/design/activities/definitions/definition-1", route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(managementDefinition()) }));
  await page.route("**/design/activities/definitions/definition-1/recommendation", async route => {
    const body = route.request().postDataJSON() as {
      recommendedVersionId: string | null;
      expectedDefinitionHeadVersionId: string | null;
      reason: string;
    };
    state.recommendationRequests.push(body);
    if (state.staleNext) {
      state.staleNext = false;
      return route.fulfill({ status: 409, contentType: "application/problem+json", body: JSON.stringify({ title: "hidden lifecycle identity" }) });
    }
    state.recommendedVersionId = body.recommendedVersionId;
    return route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify({
      definitionId: "definition-1",
      headVersionId: body.expectedDefinitionHeadVersionId,
      recommendedVersionId: body.recommendedVersionId,
      changedAt: "2026-07-18T12:00:00Z",
      reason: body.reason
    }) });
  });
  await page.route(/\/design\/activities\/definitions\/definition-1\/versions\?.*/, route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(pageOf(managementVersions())) }));
  await page.route(/\/design\/activities\/versions\/(version-[12])\/dependencies\?.*/, route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify({
      root: { kind: "ActivityVersion", definitionId: "definition-1", versionId: route.request().url().includes("version-1") ? "version-1" : "version-2" },
      query: route.request().url().includes("direction=outbound")
        ? { direction: "Outbound", transitive: false, include: ["Versions"] }
        : { direction: "Inbound", transitive: true, include: ["Drafts", "Versions"] },
      consistency: route.request().url().includes("direction=outbound")
        ? { kind: "AuthoritativeDirect", isAuthoritative: true, asOfSequence: null, asOf: null, rebuildId: null }
        : { kind: "DerivedProjection", isAuthoritative: false, asOfSequence: 42, asOf: "2026-07-18T12:00:00Z", rebuildId: "rebuild-42" },
      items: [],
      nextCursor: null
    })
  }));
  await page.route(/\/design\/activities\/versions\/(version-[12])\/(retire|restore|revoke)$/, async route => {
    const match = new URL(route.request().url()).pathname.match(/\/versions\/(version-[12])\/(retire|restore|revoke)$/)!;
    const versionId = match[1];
    const action = match[2];
    const body = route.request().postDataJSON() as { reason: string; recommendationDecision?: { disposition: "Clear" | "Replace"; replacementVersionId?: string } | null };
    state.lifecycleRequests.push({ action, versionId, body });
    if (state.staleNext) {
      state.staleNext = false;
      return route.fulfill({ status: 409, contentType: "application/problem+json", body: JSON.stringify({ title: "hidden lifecycle identity" }) });
    }
    state.versions[versionId].lifecycle = action === "retire" ? "Retired" : action === "restore" ? "Active" : "Revoked";
    if (body.recommendationDecision?.disposition === "Clear") state.recommendedVersionId = null;
    if (body.recommendationDecision?.disposition === "Replace") state.recommendedVersionId = body.recommendationDecision.replacementVersionId ?? null;
    if (state.ambiguousNext) {
      state.ambiguousNext = false;
      return route.abort("connectionreset");
    }
    return route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify({
      versionId,
      lifecycle: state.versions[versionId].lifecycle,
      reason: body.reason,
      changedAt: "2026-07-18T12:00:00Z"
    }) });
  });
  await page.route(/\/design\/activities\/versions\/(version-[12])$/, route => {
    const versionId = new URL(route.request().url()).pathname.split("/").at(-1)!;
    const current = state.versions[versionId];
    return route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify({
      ...sourceVersionDetail(),
      definition: managementDefinition().definition,
      versionId,
      version: current.version,
      lifecycle: current.lifecycle
    }) });
  });
  return state;
}

async function mockActivityDependencyExplorer(page: Page, options: { sourceOwned?: boolean } = {}) {
  const state = {
    nextFailure: null as 409 | 410 | null,
    privateRootStatus: null as 403 | 404 | null,
    restartCount: 0,
    requestedUrls: [] as string[]
  };
  const versions = ["version-1", "version-2", "version-3"].map((versionId, index) => ({
    version: {
      versionId,
      definitionId: "definition-1",
      version: `${index + 1}.0.0`,
      lifecycle: "Active",
      publishedAt: "2026-07-18T12:00:00Z"
    },
    providerKey: "elsa.activity-graph",
    providerSchemaVersion: "1",
    isRecommended: versionId === "version-1",
    actions: []
  }));
  const reference = (versionId = "version-1") => ({
    kind: "ActivityVersion",
    definitionId: "definition-1",
    versionId,
    version: versionId === "version-1" ? "1.0.0" : versionId === "version-2" ? "2.0.0" : "3.0.0",
    draftId: null,
    revision: null,
    templateHash: `sha256:${versionId}`,
    tenantId: "tenant-1",
    lifecycle: "Active"
  });
  const owner = (occurrenceId: string) => ({
    kind: "WorkflowDraft",
    definitionId: "workflow-definition-1",
    versionId: null,
    version: null,
    draftId: "workflow-draft-1",
    revision: 7,
    templateHash: null,
    tenantId: "tenant-1",
    lifecycle: "Active",
    occurrenceId
  });
  const item = (occurrenceId: string, transitive: boolean, cycle = false) => {
    const ownerReference = owner(occurrenceId);
    const rootReference = reference();
    return {
      relationshipId: `relationship-${occurrenceId}`,
      owner: ownerReference,
      dependency: rootReference,
      occurrence: { occurrenceId, nodeOrigin: [{ kind: "AuthoredNode", id: occurrenceId }] },
      isDirect: !transitive,
      depth: transitive ? 2 : 1,
      path: cycle ? [rootReference, ownerReference, rootReference] : [ownerReference, rootReference]
    };
  };
  const evidence = (
    query: URLSearchParams,
    items: unknown[],
    nextCursor: string | null
  ) => {
    const inbound = query.get("direction") === "inbound";
    return {
      root: reference(),
      query: {
        direction: inbound ? "Inbound" : "Outbound",
        transitive: query.get("transitive") === "true",
        include: ["Drafts", "Versions"]
      },
      consistency: inbound
        ? { kind: "DerivedProjection", isAuthoritative: false, asOfSequence: 91, asOf: "2026-07-18T12:00:00Z", rebuildId: "rebuild-91" }
        : { kind: "AuthoritativeDirect", isAuthoritative: true, asOfSequence: null, asOf: null, rebuildId: null },
      items,
      nextCursor
    };
  };

  await page.route("**/capabilities", route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify({ capabilities: [{ id: "elsa.api.activity-design", contractVersion: "1", links: [
      { rel: "activity-definition", href: "design/activities/definitions/{definitionId}", templated: true },
      { rel: "activity-definition-versions", href: "design/activities/definitions/{definitionId}/versions", templated: true },
      { rel: "activity-definition-version", href: "design/activities/versions/{versionId}", templated: true },
      { rel: "activity-version-export", href: "design/activities/versions/{versionId}/export", templated: true }
    ] }] })
  }));
  const managementDefinition = options.sourceOwned
    ? {
        ...definition(),
        definition: {
          ...definition().definition,
          contentAuthority: { kind: "ProviderSource", authorityKey: "contoso.catalog", sourceId: "invoice-source" }
        }
      }
    : definition();
  await page.route("**/design/activities/definitions/definition-1", route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify({
      ...managementDefinition,
      lifecycle: {
        ...managementDefinition.lifecycle,
        versionCount: 3,
        head: { ...managementDefinition.lifecycle.head, versionId: "version-3", version: "3.0.0" }
      }
    })
  }));
  await page.route(/\/design\/activities\/definitions\/definition-1\/versions\?.*/, route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify(pageOf(versions))
  }));
  await page.route("**/design/activities/versions/version-1", route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify(sourceVersionDetail(options.sourceOwned))
  }));
  await page.route(/\/design\/activities\/versions\/(version-[123])\/dependencies\?.*/, async route => {
    const url = route.request().url();
    state.requestedUrls.push(url);
    const parsed = new URL(url);
    const versionId = parsed.pathname.match(/versions\/(version-[123])/)?.[1] ?? "version-1";
    const query = parsed.searchParams;
    if (versionId !== "version-1" && state.privateRootStatus) {
      return route.fulfill({
        status: state.privateRootStatus,
        contentType: "application/problem+json",
        body: JSON.stringify({ title: "hidden-private-owner" })
      });
    }
    if (query.has("cursor") && state.nextFailure) {
      const status = state.nextFailure;
      state.nextFailure = null;
      if (status === 409) {
        return route.fulfill({
          status,
          contentType: "application/problem+json",
          body: JSON.stringify({ title: "hidden-owner-from-conflict" })
        });
      }
      return route.fulfill({
        status,
        contentType: "application/problem+json",
        body: JSON.stringify({ title: "hidden-expired-watermark" })
      });
    }
    const inbound = query.get("direction") === "inbound";
    const transitive = query.get("transitive") === "true";
    if (query.has("cursor")) {
      return route.fulfill({
        status: 200,
        contentType: "application/json",
        body: JSON.stringify(evidence(query, [item(transitive ? "transitive-page-2" : "occurrence-c", transitive)], null))
      });
    }
    if (transitive) {
      state.restartCount += 1;
      const occurrenceId = state.restartCount > 1 ? "transitive-restarted" : "transitive-confirmed";
      return route.fulfill({
        status: 200,
        contentType: "application/json",
        body: JSON.stringify(evidence(query, [item(occurrenceId, true)], "transitive-cursor"))
      });
    }
    const firstItems = inbound
      ? [item("workflow-use-a", false)]
      : [item("occurrence-a", false, true), item("occurrence-b", false)];
    return route.fulfill({
      status: 200,
      contentType: "application/json",
      body: JSON.stringify(evidence(query, firstItems, inbound ? null : "cursor-2"))
    });
  });
  return state;
}

async function mockActivityFork(page: Page, outcome: "success" | "unsupported" | "collision" = "success") {
  const previewRequests: unknown[] = [];
  const applyRequests: unknown[] = [];
  const source = {
    ...definition(),
    definition: {
      ...definition().definition,
      contentAuthority: { kind: "ProviderSource", authorityKey: "contoso.catalog", sourceId: "invoice-source" }
    },
    lifecycle: {
      ...definition().lifecycle,
      draftCount: 0,
      head: { ...definition().lifecycle.head, providerKey: "elsa.activity-graph" },
      recommendation: { ...definition().lifecycle.recommendation, providerKey: "elsa.activity-graph" }
    },
    actions: [{ action: "fork-definition", allowed: true }]
  };
  await page.route("**/capabilities", route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify({ capabilities: [{ id: "elsa.api.activity-design", contractVersion: "1", links: [
      { rel: "activity-definitions", href: "design/activities/definitions" },
      { rel: "activity-authoring-capabilities", href: "design/activities/authoring-capabilities" },
      { rel: "activity-definition", href: "design/activities/definitions/{definitionId}", templated: true },
      { rel: "activity-definition-draft", href: "design/activities/drafts/{draftId}", templated: true },
      { rel: "activity-definition-versions", href: "design/activities/definitions/{definitionId}/versions", templated: true },
      { rel: "activity-definition-version", href: "design/activities/versions/{versionId}", templated: true },
      { rel: "activity-version-export", href: "design/activities/versions/{versionId}/export", templated: true },
      { rel: "activity-definition-fork-preview", href: "design/activities/definitions/{definitionId}/fork-previews", templated: true },
      { rel: "activity-definition-fork-apply", href: "design/activities/fork-candidates/{candidateId}/apply", templated: true },
      { rel: "activity-definition-fork-status", href: "design/activities/forks/{idempotencyKey}", templated: true }
    ] }] })
  }));
  await page.route("**/design/activities/definitions/definition-1", route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(source) }));
  await page.route(/\/design\/activities\/definitions\/definition-1\/versions\?.*/, route => route.fulfill({ json: pageOf([{ ...version(), providerKey: "elsa.activity-graph" }]) }));
  await page.route("**/design/activities/versions/version-1", route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(sourceVersionDetail(true)) }));
  await page.route("**/design/activities/authoring-capabilities", route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(browserAuthoringCapabilities()) }));
  await page.route("**/design/activities/definitions/definition-1/fork-previews", async route => {
    previewRequests.push(route.request().postDataJSON());
    if (outcome === "unsupported") {
      return route.fulfill({
        status: 422,
        contentType: "application/problem+json",
        body: JSON.stringify({ title: "Unsupported migration", errorCode: "activity.provider.migration-unsupported" })
      });
    }
    return route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(browserForkPreview()) });
  });
  await page.route("**/design/activities/fork-candidates/candidate-signed/apply", async route => {
    const request = route.request().postDataJSON() as { idempotencyKey: string };
    applyRequests.push(request);
    if (outcome === "collision") {
      return route.fulfill({
        status: 409,
        contentType: "application/problem+json",
        body: JSON.stringify({ title: "Identity collision", errorCode: "activity.fork.collision" })
      });
    }
    return route.fulfill({
      status: 201,
      contentType: "application/json",
      body: JSON.stringify({ ...browserForkReceipt(), idempotencyKey: request.idempotencyKey })
    });
  });
  await page.route("**/design/activities/drafts/draft-fork", route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify({
    ...managementDraftDetail("draft-fork", null, "version-1"),
    definitionId: "definition-fork"
  }) }));
  return { previewRequests, applyRequests };
}

function browserForkPreview() {
  return {
    candidateId: "candidate-signed",
    requestFingerprint: `sha256:${"a".repeat(64)}`,
    status: "Reserved",
    accessBinding: { fingerprint: `sha256:${"b".repeat(64)}` },
    source: { definitionId: "definition-1", versionId: "version-1", version: "1.0.0", lifecycle: "Active", providerKey: "elsa.activity-graph", providerSchemaVersion: "1", providerFingerprint: `sha256:${"c".repeat(64)}` },
    presentation: { category: "Finance", displayName: "Invoice evaluator", description: "Evaluates invoice policy." },
    target: { definitionId: "definition-fork", activityTypeKey: "elsa.user.invoice-evaluator.forked", draftId: "draft-fork", providerKey: "elsa.activity-graph", providerSchemaVersion: "1", manifestFingerprint: `sha256:${"d".repeat(64)}`, contract: browserContract() },
    providerMigration: { sourceProviderKey: "elsa.activity-graph", sourceProviderSchemaVersion: "1", targetProviderKey: "elsa.activity-graph", targetProviderSchemaVersion: "1", targetManifestFingerprint: `sha256:${"d".repeat(64)}`, diagnostics: [] },
    contractComparison: { sourceFingerprint: `sha256:${"e".repeat(64)}`, targetFingerprint: `sha256:${"e".repeat(64)}`, isCompatible: true, changes: [] },
    createdAt: "2026-07-17T10:00:00Z",
    expiresAt: "2026-07-17T10:15:00Z"
  };
}

function browserForkReceipt() {
  return {
    idempotencyKey: "activity-fork-apply-browser",
    candidateId: "candidate-signed",
    requestFingerprint: `sha256:${"a".repeat(64)}`,
    outcome: "Applied",
    accessBinding: { fingerprint: `sha256:${"b".repeat(64)}` },
    definition: { ...definition().definition, definitionId: "definition-fork", activityTypeKey: "elsa.user.invoice-evaluator.forked", contentAuthority: { kind: "Design", authorityKey: "elsa.activity-design" }, forkedFrom: { definitionId: "definition-1", versionId: "version-1", version: "1.0.0" } },
    draft: { ...draft().draft, draftId: "draft-fork", definitionId: "definition-fork", revision: 1 },
    appliedAt: "2026-07-17T10:01:00Z"
  };
}

async function mockActivityDefinitionAuthoring(page: Page) {
  const state = {
    conflictNextSave: false,
    conflictCopyPayload: null as unknown,
    validationMode: "invalid" as "invalid" | "valid" | "forbidden" | "not-found" | "unavailable" | "stale",
    catalogBlocked: false,
    releaseCatalog: () => {},
    draft: authoringDraft("activity-draft-browser", 1, initialGraphPayload()),
    draftsById: new Map<string, ReturnType<typeof authoringDraft>>(),
    draftCreationRequests: [] as unknown[],
    candidateValidationRequests: [] as unknown[],
    publishedDraftIds: [] as string[],
    publishedVersions: [] as Array<{ versionId: string; version: string; draft: ReturnType<typeof authoringDraft> }>,
    headVersionId: null as string | null,
    recommendedVersionId: null as string | null,
    publicationWrites: 0,
    appliedPublications: 0,
    proposalApplies: 0,
    lastProposalApply: null as unknown,
    receiptLookups: 0,
    requestedVersions: [] as string[],
    publishMode: "normal" as "normal" | "ambiguous" | "stale" | "unknown",
    preflightMode: "valid" as "valid" | "invalid",
    latestReceipt: null as ReturnType<typeof browserPublicationReceipt> | null,
    testRunWrites: 0,
    testRunReceiptLookups: 0,
    testRunReceiptMisses: 0,
    testRunStatusReads: 0,
    testRunCancellations: 0,
    testRunMode: "normal" as "normal" | "ambiguous" | "dispatch-rejected" | "preparation-rejected",
    testRunStatuses: [] as string[],
    testRunExpired: false,
    testRunIncludePublishedResult: true,
    testRunInspectionMode: "normal" as "normal" | "empty" | "unavailable",
    testRunOutputCount: 1,
    testRunOrdinal: 0,
    testRunIdempotencyKeys: [] as string[],
    testRunSourceVersionId: null as string | null,
    lastTestRunRequest: null as unknown,
    latestTestRun: null as ReturnType<typeof browserActivityTestRun> | null
  };
  let releaseCatalog!: () => void;
  const catalogGate = new Promise<void>(resolve => { releaseCatalog = resolve; });
  state.releaseCatalog = releaseCatalog;
  state.draftsById.set(state.draft.draftId, state.draft);
  await page.route("**/capabilities", route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(authoringApiCapabilities()) }));
  await page.route(/\/design\/activities\/definitions\?.*/, route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(pageOf([])) }));
  await page.route("**/design/activities/authoring-capabilities", route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(authoringCapabilities()) }));
  await page.route("**/expressions/descriptors", route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify({ items: [{ type: "Python", displayName: "Python", editingMode: "text" }] }) }));
  await page.route("**/design/activities/catalog", async route => {
    if (state.catalogBlocked) await catalogGate;
    await route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify({ activities: [catalogActivity("sequence-v1", "Sequence"), catalogActivity("flowchart-v1", "Flowchart"), catalogActivity("write-line-v1", "Write line"), catalogActivity("delay-v1", "Delay")] }) });
  });
  await page.route("**/design/activities/definitions", async route => {
    if (route.request().method() !== "POST") return route.fallback();
    const body = route.request().postDataJSON() as { provider: { payload: unknown } };
    state.draft = authoringDraft("activity-draft-browser", 1, body.provider.payload);
    state.draftsById.set(state.draft.draftId, state.draft);
    await route.fulfill({ status: 201, contentType: "application/json", body: JSON.stringify({ definition: authoringDefinition(), draft: authoringDraftSummary(state.draft) }) });
  });
  await page.route("**/design/activities/definitions/activity-def-browser", route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify(authoringManagementDefinition(state))
  }));
  await page.route(/\/design\/activities\/definitions\/activity-def-browser\/versions\?.*/, route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify(pageOf(state.publishedVersions.map(item => ({
      version: { versionId: item.versionId, definitionId: "activity-def-browser", version: item.version, lifecycle: "Active", publishedAt: "2026-07-17T11:00:00Z" },
      providerKey: item.draft.provider.providerKey,
      providerSchemaVersion: item.draft.provider.schemaVersion,
      isRecommended: state.recommendedVersionId === item.versionId,
      actions: [{ action: "clone-draft", allowed: true }]
    }))))
  }));
  await page.route(/\/design\/activities\/versions\/([^/]+)$/, route => {
    const versionId = new URL(route.request().url()).pathname.split("/").at(-1)!;
    const item = state.publishedVersions.find(candidate => candidate.versionId === versionId);
    if (!item) return route.fulfill({ status: 404, contentType: "application/problem+json", body: JSON.stringify({ title: "Version not found" }) });
    return route.fulfill({
      status: 200,
      contentType: "application/json",
      body: JSON.stringify({
        definition: { ...authoringDefinition(), headVersionId: state.headVersionId, recommendedVersionId: state.recommendedVersionId },
        versionId: item.versionId,
        version: item.version,
        sourceDraftId: item.draft.draftId,
        sourceVersionId: item.draft.sourceVersionId,
        contract: item.draft.contract,
        provider: item.draft.provider,
        activityPresentation: [],
        lifecycle: "Active",
        publishedAt: "2026-07-17T11:00:00Z"
      })
    });
  });
  await page.route("**/design/activities/definitions/activity-def-browser/drafts", async route => {
    if (route.request().method() !== "POST") return route.fallback();
    const request = route.request().postDataJSON() as { sourceVersionId: string; presentationLabel: string | null };
    state.draftCreationRequests.push(request);
    const source = state.publishedVersions.find(item => item.versionId === request.sourceVersionId);
    if (!source) return route.fulfill({ status: 404, contentType: "application/problem+json", body: JSON.stringify({ title: "Version not found" }) });
    const clone = {
      ...authoringDraft("activity-draft-browser-follow-up", 1, source.draft.provider.payload),
      sourceVersionId: source.versionId,
      contract: source.draft.contract,
      provider: source.draft.provider,
      layout: source.draft.layout,
      presentationLabel: request.presentationLabel
    };
    state.draft = clone;
    state.draftsById.set(clone.draftId, clone);
    return route.fulfill({ status: 201, contentType: "application/json", body: JSON.stringify(clone) });
  });
  await page.route(/\/design\/activities\/drafts\/[^/]+$/, async route => {
    const draftId = new URL(route.request().url()).pathname.split("/").at(-1)!;
    const current = state.draft.draftId === draftId ? state.draft : state.draftsById.get(draftId);
    if (!current) return route.fulfill({ status: 404, contentType: "application/problem+json", body: JSON.stringify({ title: "Draft not found" }) });
    if (route.request().method() === "GET") return route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(current) });
    if (route.request().method() === "PUT") {
      const body = route.request().postDataJSON() as { expectedRevision: number; provider: { payload: unknown }; layout: unknown[]; contract: ReturnType<typeof authoringDraft>["contract"]; presentationLabel?: string | null };
      if (state.conflictNextSave) {
        state.conflictNextSave = false;
        return route.fulfill({ status: 409, contentType: "application/problem+json", body: JSON.stringify({ title: "Stale revision", status: 409, errorCode: "activity.draft.stale-revision", recovery: { currentRevision: current.revision + 1, relation: "activity-draft-conflict-copies" } }) });
      }
      const saved = { ...current, revision: body.expectedRevision + 1, provider: { ...current.provider, payload: body.provider.payload }, layout: body.layout, contract: body.contract, presentationLabel: body.presentationLabel ?? null, updatedAt: new Date().toISOString() };
      state.draftsById.set(draftId, saved);
      if (state.draft.draftId === draftId) state.draft = saved;
      return route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(saved) });
    }
    return route.fallback();
  });
  await page.route("**/design/activities/drafts/activity-draft-browser/contract-proposals", async route => {
    const body = route.request().postDataJSON() as { expectedRevision: number };
    const hasCurrency = state.draft.contract.inputs.some(input => input.referenceKey === "currency");
    await route.fulfill({
      status: 200,
      contentType: "application/json",
      body: JSON.stringify({
        draftId: state.draft.draftId,
        revision: body.expectedRevision,
        providerKey: state.draft.provider.providerKey,
        providerSchemaVersion: state.draft.provider.schemaVersion,
        manifestFingerprint: state.draft.provider.manifestFingerprint,
        proposalFingerprint: `sha256:proposal-${body.expectedRevision}`,
        changes: hasCurrency ? [] : [{
          changeId: "input:add:currency",
          operation: "Add",
          memberKind: "Input",
          referenceKey: "currency",
          input: browserContractInput()
        }],
        diagnostics: []
      })
    });
  });
  await page.route("**/design/activities/drafts/activity-draft-browser/contract-proposals/apply", async route => {
    const body = route.request().postDataJSON();
    state.proposalApplies += 1;
    state.lastProposalApply = body;
    state.draft = {
      ...state.draft,
      revision: state.draft.revision + 1,
      contract: { ...state.draft.contract, inputs: [...state.draft.contract.inputs, browserContractInput()] },
      updatedAt: new Date().toISOString()
    };
    await route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(state.draft) });
  });
  await page.route("**/design/activities/drafts/activity-draft-browser/conflict-copies", async route => {
    const body = route.request().postDataJSON() as { provider: { payload: unknown }; layout: unknown[]; contract: ReturnType<typeof authoringDraft>["contract"]; presentationLabel?: string | null };
    state.conflictCopyPayload = body.provider.payload;
    state.draft = { ...authoringDraft("activity-draft-recovery", 1, body.provider.payload), layout: body.layout, contract: body.contract, presentationLabel: body.presentationLabel ?? null };
    await route.fulfill({ status: 201, contentType: "application/json", body: JSON.stringify(state.draft) });
  });
  await page.route("**/design/activities/drafts/activity-draft-browser/validate", async route => {
    const body = route.request().postDataJSON() as { expectedRevision: number };
    if (state.validationMode === "forbidden") {
      return route.fulfill({ status: 403, contentType: "application/problem+json", body: JSON.stringify({ title: "hidden validation identity" }) });
    }
    if (state.validationMode === "not-found") {
      return route.fulfill({ status: 404, contentType: "application/problem+json", body: JSON.stringify({ title: "hidden validation identity" }) });
    }
    if (state.validationMode === "unavailable") {
      return route.fulfill({ status: 503, contentType: "application/problem+json", body: JSON.stringify({ title: "hidden validation identity" }) });
    }
    if (state.validationMode === "stale") {
      return route.fulfill({
        status: 409,
        contentType: "application/problem+json",
        body: JSON.stringify({
          title: "Stale revision",
          errorCode: "activity.draft.stale-revision",
          recovery: { currentRevision: state.draft.revision + 1 }
        })
      });
    }
    const diagnostics = state.validationMode === "valid" ? [] : [
      {
        code: "activity.contract.outcome-required",
        severity: "Error",
        message: "The required outcome must be retained.",
        subject: { kind: "ActivityDraft", id: state.draft.draftId, revision: body.expectedRevision },
        location: { jsonPointer: "/contract/outcomes/0/referenceKey", referenceKey: "done" },
        remediation: "Retain the provider-required outcome.",
        metadata: {}
      },
      {
        code: "activity.graph.root-required",
        severity: "Error",
        message: "Choose a root activity.",
        subject: { kind: "ActivityDraft", id: state.draft.draftId, revision: body.expectedRevision },
        location: { providerKey: "elsa.activity-graph", jsonPointer: "/rootActivity/activityVersionId", referenceKey: "root" },
        remediation: "Choose an exact root activity version.",
        metadata: {}
      },
      {
        code: "activity.future-location",
        severity: "Warning",
        message: "A future location needs attention.",
        subject: { kind: "ActivityDraft", id: state.draft.draftId, revision: body.expectedRevision },
        location: { jsonPointer: "/future/location" },
        remediation: "Use an authorized editor that supports this location.",
        metadata: {}
      },
      {
        code: "activity.provider.editor-unavailable",
        severity: "Warning",
        message: "The provider-owned location needs attention.",
        subject: { kind: "ActivityDraft", id: "hidden-provider-subject-id", revision: body.expectedRevision },
        location: { providerKey: "hidden.provider", jsonPointer: "/hidden/provider-location", referenceKey: "hidden-reference" },
        remediation: "Use an authorized provider editor when one is available.",
        metadata: {}
      }
    ];
    return route.fulfill({
      status: 200,
      contentType: "application/json",
      body: JSON.stringify({
        draftId: state.draft.draftId,
        revision: body.expectedRevision,
        isValid: diagnostics.length === 0,
        validatedAt: new Date().toISOString(),
        diagnostics
      })
    });
  });
  await page.route(/\/design\/activities\/versions\/([^/]+)\/candidate-validation$/, async route => {
    const versionId = new URL(route.request().url()).pathname.split("/").at(-2)!;
    state.candidateValidationRequests.push({ versionId, body: route.request().postDataJSON() });
    const diagnostics = state.validationMode === "valid" ? [] : [{
      code: "activity.graph.root-required",
      severity: "Error",
      message: "Choose a root activity.",
      subject: { kind: "ActivityVersion", id: versionId },
      location: { providerKey: "elsa.activity-graph", jsonPointer: "/rootActivity/activityVersionId", referenceKey: "root" },
      remediation: "Choose an exact root activity version.",
      metadata: {}
    }];
    await route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify({
      state: diagnostics.length === 0 ? "validated" : "invalid",
      validation: { draftId: versionId, revision: 0, isValid: diagnostics.length === 0, validatedAt: new Date().toISOString(), diagnostics }
    }) });
  });
  await page.route(/\/design\/activities\/drafts\/[^/]+\/publication-preflight$/, async route => {
    const draftId = new URL(route.request().url()).pathname.split("/").at(-2)!;
    const body = route.request().postDataJSON() as { expectedDraftRevision: number; expectedDefinitionHeadVersionId?: string | null };
    const invalid = state.preflightMode === "invalid";
    await route.fulfill({
      status: 200,
      contentType: "application/json",
      body: JSON.stringify(browserPublicationPreflight(
        body.expectedDraftRevision,
        state.headVersionId,
        invalid,
        draftId
      ))
    });
  });
  await page.route(/\/design\/activities\/drafts\/[^/]+\/publish$/, async route => {
    const draftId = new URL(route.request().url()).pathname.split("/").at(-2)!;
    const draft = state.draft.draftId === draftId ? state.draft : state.draftsById.get(draftId);
    if (!draft) return route.fulfill({ status: 404, contentType: "application/problem+json", body: JSON.stringify({ title: "Draft not found" }) });
    const body = route.request().postDataJSON() as { version: string; idempotencyKey: string; expectedDraftRevision: number; expectedDefinitionHeadVersionId?: string | null; reviewToken: string };
    state.publicationWrites += 1;
    state.requestedVersions.push(body.version);
    if (state.publishMode === "stale") {
      return route.fulfill({
        status: 409,
        contentType: "application/problem+json",
        body: JSON.stringify({ title: "Stale review", errorCode: "activity.publication.review-stale" })
      });
    }
    if (state.publishMode === "unknown") {
      state.publishMode = "normal";
      return route.abort("connectionreset");
    }
    const versionId = `published-version-${state.appliedPublications + 1}`;
    state.appliedPublications += 1;
    state.headVersionId = versionId;
    state.recommendedVersionId ??= versionId;
    state.publishedVersions.push({ versionId, version: body.version, draft });
    state.publishedDraftIds.push(draftId);
    const publishedDraft = { ...draft, status: "published" };
    state.draftsById.set(draftId, publishedDraft);
    if (state.draft.draftId === draftId) state.draft = publishedDraft;
    state.latestReceipt = browserPublicationReceipt(
      body.idempotencyKey,
      body.version,
      body.expectedDraftRevision,
      body.expectedDefinitionHeadVersionId ?? null,
      body.reviewToken,
      versionId,
      draftId
    );
    if (state.publishMode === "ambiguous") {
      state.publishMode = "normal";
      return route.abort("connectionreset");
    }
    return route.fulfill({ status: 201, contentType: "application/json", body: JSON.stringify(state.latestReceipt) });
  });
  await page.route(/\/design\/activities\/publications\/[^/]+$/, async route => {
    state.receiptLookups += 1;
    await route.fulfill({
      status: state.latestReceipt ? 200 : 404,
      contentType: state.latestReceipt ? "application/json" : "application/problem+json",
      body: JSON.stringify(state.latestReceipt ?? { title: "Receipt unavailable" })
    });
  });
  await page.route("**/publishing/activity-drafts/activity-draft-browser/test-runs", async route => {
    const body = route.request().postDataJSON() as {
      expectedRevision: number;
      idempotencyKey: string;
      inputs: Record<string, unknown>;
    };
    state.testRunWrites += 1;
    state.testRunOrdinal += 1;
    state.lastTestRunRequest = body;
    state.testRunIdempotencyKeys.push(body.idempotencyKey);
    const status = state.testRunMode === "preparation-rejected" ? "ValidationRejected" : state.testRunMode === "dispatch-rejected" ? "DispatchRejected" : "DispatchAccepted";
    state.latestTestRun = browserActivityTestRun(
      state.testRunOrdinal,
      status,
      state.testRunExpired,
      body.expectedRevision);
    if (state.testRunMode === "ambiguous") {
      state.testRunMode = "normal";
      return route.abort("connectionreset");
    }
    await route.fulfill({
      status: 202,
      contentType: "application/json",
      body: JSON.stringify(state.latestTestRun)
    });
  });
  await page.route(/\/publishing\/activity-versions\/([^/]+)\/test-runs$/, async route => {
    const versionId = new URL(route.request().url()).pathname.split("/").at(-2)!;
    const body = route.request().postDataJSON() as { idempotencyKey: string; inputs: Record<string, unknown> };
    state.testRunWrites += 1;
    state.testRunOrdinal += 1;
    state.testRunSourceVersionId = versionId;
    state.lastTestRunRequest = body;
    state.testRunIdempotencyKeys.push(body.idempotencyKey);
    const status = state.testRunMode === "preparation-rejected" ? "ValidationRejected" : state.testRunMode === "dispatch-rejected" ? "DispatchRejected" : "DispatchAccepted";
    state.latestTestRun = browserActivityTestRun(
      state.testRunOrdinal, status, state.testRunExpired, 0, versionId, state.testRunIncludePublishedResult);
    if (state.testRunMode === "ambiguous") {
      state.testRunMode = "normal";
      return route.abort("connectionreset");
    }
    await route.fulfill({ status: 202, contentType: "application/json", body: JSON.stringify(state.latestTestRun) });
  });
  await page.route(/\/publishing\/activity-drafts\/activity-draft-browser\/test-runs\/idempotency\/[^/]+$/, async route => {
    state.testRunReceiptLookups += 1;
    if (state.testRunReceiptMisses > 0) {
      state.testRunReceiptMisses -= 1;
      return route.fulfill({
        status: 404,
        contentType: "application/problem+json",
        body: JSON.stringify({ title: "Receipt not visible yet" })
      });
    }
    await route.fulfill({
      status: state.latestTestRun ? 200 : 404,
      contentType: state.latestTestRun ? "application/json" : "application/problem+json",
      body: JSON.stringify(state.latestTestRun ?? { title: "Receipt unavailable" })
    });
  });
  await page.route(/\/publishing\/activity-versions\/([^/]+)\/test-runs\/idempotency\/[^/]+$/, async route => {
    state.testRunReceiptLookups += 1;
    await route.fulfill({
      status: state.latestTestRun ? 200 : 404,
      contentType: state.latestTestRun ? "application/json" : "application/problem+json",
      body: JSON.stringify(state.latestTestRun ?? { title: "Receipt unavailable" })
    });
  });
  await page.route(/\/publishing\/activity-test-runs\/[^/]+\/cancel$/, async route => {
    state.testRunCancellations += 1;
    const ordinal = state.latestTestRun ? Number(state.latestTestRun.testRunId.split("-").at(-1)) : 1;
    state.latestTestRun = browserActivityTestRun(
      ordinal,
      "Cancelled",
      state.testRunExpired,
      state.latestTestRun?.draftRevision ?? state.draft.revision,
      state.latestTestRun?.sourceVersionId,
      state.testRunIncludePublishedResult);
    await route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(state.latestTestRun) });
  });
  await page.route(/\/publishing\/activity-test-runs\/[^/]+$/, async route => {
    state.testRunStatusReads += 1;
    const status = state.testRunStatuses.shift() ?? state.latestTestRun?.status ?? "DispatchAccepted";
    const ordinal = state.latestTestRun ? Number(state.latestTestRun.testRunId.split("-").at(-1)) : 1;
    state.latestTestRun = browserActivityTestRun(
      ordinal,
      status,
      state.testRunExpired,
      state.latestTestRun?.draftRevision ?? state.draft.revision,
      state.latestTestRun?.sourceVersionId,
      state.testRunIncludePublishedResult);
    await route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(state.latestTestRun) });
  });
  await page.route(/\/runtime\/workflows\/instances\/[^/]+\/activity-executions\?.*$/, async route => {
    const url = new URL(route.request().url());
    const workflowExecutionId = decodeURIComponent(url.pathname.split("/")[4]);
    const activityExecutionId = url.searchParams.get("anchorActivityExecutionId");
    const run = state.latestTestRun;
    if (!run || run.workflowExecutionId !== workflowExecutionId || run.outerActivityExecutionId !== activityExecutionId) {
      return route.fulfill({ status: 404, contentType: "application/problem+json", body: JSON.stringify({ title: "Activity execution not found" }) });
    }
    const execution = {
      activityExecutionId,
      workflowExecutionId,
      executableNodeId: "wrapper-node-browser",
      authoredActivityId: "activity-definition-browser",
      activityType: "Elsa.Test.ActivityDefinition",
      activityTypeVersion: "1.0.0",
      status: run.status,
      executionSequence: 1,
      scheduledAt: "2026-07-19T12:00:00Z",
      startedAt: "2026-07-19T12:00:01Z",
      completedAt: "2026-07-19T12:00:02Z",
      parentActivityExecutionId: null,
      schedulingActivityExecutionId: null,
      outcomeNames: [],
      metadata: {}
    };
    return route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify({
      items: [{ execution, position: 1, previousActivityExecutionId: null, nextActivityExecutionId: null }],
      totalCount: 1,
      previousCursor: null,
      nextCursor: null
    }) });
  });
  await page.route(/\/runtime\/workflows\/instances\/[^/]+\/activity-executions\/[^/]+$/, async route => {
    const segments = new URL(route.request().url()).pathname.split("/");
    const workflowExecutionId = decodeURIComponent(segments[4]);
    const activityExecutionId = decodeURIComponent(segments[6]);
    const run = state.latestTestRun;
    if (!run || run.workflowExecutionId !== workflowExecutionId || run.outerActivityExecutionId !== activityExecutionId) {
      return route.fulfill({ status: 404, contentType: "application/problem+json", body: JSON.stringify({ title: "Activity execution not found" }) });
    }
    if (state.testRunInspectionMode === "unavailable") {
      return route.fulfill({ status: 503, contentType: "application/problem+json", body: JSON.stringify({ title: "Activity inspection unavailable" }) });
    }
    const outputs = state.testRunInspectionMode === "empty" ? [] : Array.from({ length: state.testRunOutputCount }, (_, index) => ({
      name: index === 0 ? "Greeting" : `Output ${index + 1}`,
      subject: "ActivityOutput",
      type: { typeName: "System.String" },
      captureMode: "DiagnosticSnapshot",
      capturedAt: "2026-07-19T12:00:02Z",
      snapshot: { kind: "string", preview: index === 0 ? "Hello, Ada!" : `recorded output ${index + 1}`, length: index === 0 ? 12 : 22 },
      captureReason: "TestRun",
      isSensitive: false,
      metadata: {}
    }));
    return route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify({
      activityExecutionId,
      workflowExecutionId,
      executableNodeId: "wrapper-node-browser",
      authoredActivityId: "activity-definition-browser",
      activityType: "Elsa.Test.ActivityDefinition",
      activityTypeVersion: "1.0.0",
      status: run.status,
      executionSequence: 1,
      scheduledAt: "2026-07-19T12:00:00Z",
      startedAt: "2026-07-19T12:00:01Z",
      completedAt: "2026-07-19T12:00:02Z",
      provenance: { parentActivityExecutionId: null, schedulingActivityExecutionId: null, branchId: null, iterationId: null, invocationOrigin: [] },
      outcomeNames: ["Done"],
      bookmarks: [],
      incidents: [],
      valueSnapshots: [...outputs, {
        name: "Reference",
        subject: "ActivityInput",
        type: { typeName: "System.String" },
        captureMode: "DiagnosticSnapshot",
        capturedAt: "2026-07-19T12:00:02Z",
        snapshot: { kind: "string", preview: "invoice-42", length: 10 },
        captureReason: "TestRun",
        isSensitive: false,
        metadata: {}
      }],
      metadata: {}
    }) });
  });
  await page.route("**/design/activities/drafts/activity-draft-recovery", route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(state.draft) }));
  return state;
}

async function mockReusableBoundaryJourney(page: Page) {
  const state: {
    dispatchWrites: number;
    draftWrites: number;
    draftReads: number;
    submittedRoot: unknown;
    boundaryLayoutReads: number;
    descendantReads: number;
    boundarySnapshotReads: number;
  } = {
    dispatchWrites: 0,
    draftWrites: 0,
    draftReads: 0,
    submittedRoot: null,
    boundaryLayoutReads: 0,
    descendantReads: 0,
    boundarySnapshotReads: 0
  };
  let workflowDraft = {
    id: "workflow-draft-1",
    definitionId: "workflow-definition-1",
    state: { rootActivity: null as Record<string, unknown> | null },
    layout: [] as unknown[],
    validationErrors: [] as unknown[]
  };
  await page.unroute("**/capabilities");
  await page.unroute("**/design/activities/catalog");
  await page.route("**/capabilities", route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify({ capabilities: [
      {
        id: "elsa.api.activity-design",
        contractVersion: "1",
        links: [
          { rel: "activity-catalog", href: "design/activities/catalog" },
          { rel: "recommended-activity-definitions", href: "design/activities/definitions/picker" },
          { rel: "activity-definition-version", href: "design/activities/versions/{versionId}", templated: true },
          { rel: "activity-version-export", href: "design/activities/versions/{versionId}/export", templated: true }
        ]
      },
      {
        id: "elsa.api.workflow-design",
        contractVersion: "1",
        links: [
          { rel: "workflow-drafts", href: "design/workflows/drafts/{draftId}", templated: true }
        ]
      },
      {
        id: "elsa.api.runtime",
        contractVersion: "1",
        links: [
          { rel: "workflow-execute", href: "runtime/executables/{artifactId}/execute", templated: true },
          { rel: "activity-execution", href: "runtime/workflows/instances/{workflowExecutionId}/activity-executions/{activityExecutionId}", templated: true },
          { rel: "activity-execution-descendants", href: "runtime/workflows/instances/{workflowExecutionId}/activity-executions/{activityExecutionId}/descendants", templated: true },
          { rel: "activity-execution-layout", href: "runtime/workflows/instances/{workflowExecutionId}/activity-executions/{activityExecutionId}/layout", templated: true }
        ]
      }
    ] })
  }));
  await page.route("**/design/activities/catalog", route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify({ activities: [
      reusableCatalogActivity("published-version-10", "10.0.0"),
      reusableCatalogActivity("published-version-1", "2.0.0")
    ] })
  }));
  await page.route(/\/design\/activities\/definitions\/picker\?.*/, route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify({
      items: [{
        definitionId: "activity-def-browser",
        activityTypeKey: "elsa.user.browser-graph-activity",
        tenantId: "browser-tenant",
        category: "Browser tests",
        displayName: "Published browser activity",
        description: "A reusable activity boundary.",
        versionId: "published-version-1",
        version: "2.0.0",
        isAvailable: true,
        unavailableReason: null
      }],
      nextOffset: null
    })
  }));
  await page.route("**/design/activities/versions/published-version-1", route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify({
      definition: {
        definitionId: "activity-def-browser",
        recommendedVersionId: "published-version-1"
      },
      versionId: "published-version-1",
      version: "2.0.0",
      lifecycle: "Active",
      provider: {
        providerKey: "elsa.activity-graph",
        schemaVersion: "1"
      },
      contract: { contractSchemaVersion: "1", inputs: [], outputs: [], outcomes: [] },
      publishedAt: "2026-07-17T10:00:00Z"
    })
  }));
  await page.route("**/design/workflows/drafts/workflow-draft-1", async route => {
    if (route.request().method() === "PUT") {
      state.draftWrites += 1;
      const submitted = route.request().postDataJSON() as {
        state: { rootActivity?: Record<string, unknown> | null };
        layout: unknown[];
      };
      state.submittedRoot = submitted.state.rootActivity ?? null;
      const root = submitted.state.rootActivity;
      workflowDraft = {
        ...workflowDraft,
        state: {
          rootActivity: root ? {
            nodeId: root.nodeId,
            activityVersionId: root.activityVersionId,
            inputs: root.inputs,
            outputs: root.outputs,
            structure: root.structure
          } : null
        },
        layout: submitted.layout
      };
      return route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(workflowDraft) });
    }

    state.draftReads += 1;
    return route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(workflowDraft) });
  });
  await page.route("**/runtime/executables/workflow-artifact-1/execute", route => {
    state.dispatchWrites += 1;
    return route.fulfill({
      status: 202,
      contentType: "application/json",
      body: JSON.stringify({ workflowExecutionId: "workflow-execution-1" })
    });
  });
  await page.route("**/runtime/workflows/instances/workflow-execution-1/activity-executions/boundary-execution-1", route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify(boundaryInspection())
  }));
  await page.route("**/runtime/workflows/instances/workflow-execution-1/activity-executions/descendant-execution-1", route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify(descendantInspection())
  }));
  await page.route("**/runtime/workflows/instances/workflow-execution-1/activity-executions/faulted-execution-1", route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify(faultedAttemptInspection())
  }));
  await page.route("**/runtime/workflows/instances/workflow-execution-1/activity-executions/loop-execution-1", route => route.fulfill({
    status: 403,
    contentType: "application/problem+json",
    body: JSON.stringify({
      errorCode: "activity.execution.values.forbidden",
      detail: "Value evidence is not authorized for this execution."
    })
  }));
  await page.route("**/runtime/workflows/instances/workflow-execution-1/activity-executions/nested-boundary-execution-1", route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify(nestedBoundaryInspection())
  }));
  await page.route(/\/runtime\/workflows\/instances\/workflow-execution-1\/activity-executions\/boundary-execution-1\/descendants\?/, route => {
    state.descendantReads += 1;
    const url = new URL(route.request().url());
    const cursor = url.searchParams.get("cursor");
    expect(url.searchParams.get("limit")).toBe("100");
    expect(url.searchParams.get("include")).toBe("outcomes,bookmarks,incidents");
    if (cursor === "cursor-expired") {
      return route.fulfill({
        status: 410,
        contentType: "application/problem+json",
        body: JSON.stringify({
          errorCode: "activity.cursor.expired",
          detail: "The hierarchy snapshot expired; restart from the first page."
        })
      });
    }
    if (cursor === "cursor-binding-mismatch") {
      return route.fulfill({
        status: 409,
        contentType: "application/problem+json",
        body: JSON.stringify({
          errorCode: "activity.cursor.binding-mismatch",
          detail: "The hierarchy cursor no longer matches the current request."
        })
      });
    }

    state.boundarySnapshotReads += 1;
    const watermark = state.boundarySnapshotReads === 1 ? 5 : state.boundarySnapshotReads === 2 ? 6 : 7;
    return route.fulfill({
      status: 200,
      contentType: "application/json",
      body: JSON.stringify({
        root: {
          workflowExecutionId: "workflow-execution-1",
          activityExecutionId: "boundary-execution-1",
          executionScopeId: "scope-invoice",
          definitionVersionId: "published-version-1",
          templateHash: "sha256:invoice-v2"
        },
        committedThroughSequence: watermark,
        effectiveLimit: 100,
        items: [
          {
            ...hierarchyBrowserItem("faulted-execution-1", "invoice-write", "Elsa.WriteLine", 2),
            status: "Faulted",
            attempt: {
              attemptNumber: 1,
              firstAttemptActivityExecutionId: "faulted-execution-1",
              previousAttemptActivityExecutionId: null,
              totalAttempts: 2
            },
            incidentCount: 1,
            blockingIncidentCount: 1
          },
          {
            ...hierarchyBrowserItem("descendant-execution-1", "invoice-write", "Elsa.WriteLine", 3),
            status: "Cancelling",
            attempt: {
              attemptNumber: 2,
              firstAttemptActivityExecutionId: "faulted-execution-1",
              previousAttemptActivityExecutionId: "faulted-execution-1",
              totalAttempts: 2
            },
            bookmarkCount: 1,
            incidentCount: 1
          },
          {
            ...hierarchyBrowserItem(
              "long-activity-execution-1",
              "long-node",
              "Elsa.Activities.Test.LongUnusuallyLongActivityNameWithManyWordsAndCompoundSegments",
              4
            ),
            bookmarkCount: 1234567890,
            incidentCount: 987654321
          },
          {
            ...hierarchyBrowserItem("loop-execution-1", "removed-loop", "Contoso.RemovedActivity", 4),
            iterationId: "loop-7"
          },
          {
            ...hierarchyBrowserItem("nested-boundary-execution-1", "nested-boundary", "Contoso.NestedEvaluator", 5),
            boundary: nestedBoundaryInspection().boundary
          }
        ],
        nextCursor: watermark === 5
          ? "cursor-expired"
          : watermark === 6
            ? "cursor-binding-mismatch"
            : null
      })
    });
  });
  await page.route("**/runtime/workflows/instances/workflow-execution-1/activity-executions/boundary-execution-1/layout", route => {
    state.boundaryLayoutReads += 1;
    return route.fulfill({
      status: 200,
      contentType: "application/json",
      body: JSON.stringify({
        workflowExecutionId: "workflow-execution-1",
        activityExecutionId: "boundary-execution-1",
        artifactId: "workflow-artifact-1",
        sourceReferenceId: "workflow-source-1",
        selection: "ExecutedReference",
        boundaryOrigin: [{ kind: "TemplateBoundary", id: "published-version-1" }],
        templateHash: "sha256:invoice-v2",
        nodes: [{
          templateNodeId: "template-write",
          authoredActivityId: "write",
          executableNodeId: "invoice-write",
          x: 120,
          y: 80,
          hasPinnedGeometry: true
        }],
        connections: [],
        nestedBoundaries: [{
          activityExecutionId: "nested-boundary-execution-1",
          executableNodeId: "nested-boundary",
          templateHash: "sha256:nested-v1",
          layoutAvailable: true
        }]
      })
    });
  });
  await page.route(/\/runtime\/workflows\/instances\/workflow-execution-1\/activity-executions\/nested-boundary-execution-1\/descendants\?limit=100&include=outcomes%2Cbookmarks%2Cincidents$/, route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify({
      root: {
        workflowExecutionId: "workflow-execution-1",
        activityExecutionId: "nested-boundary-execution-1",
        executionScopeId: "scope-nested",
        definitionVersionId: "nested-version-1",
        templateHash: "sha256:nested-v1"
      },
      committedThroughSequence: 6,
      effectiveLimit: 100,
      items: [hierarchyBrowserItem("nested-child-execution-1", "nested-write", "Elsa.WriteLine", 6)],
      nextCursor: null
    })
  }));
  await page.route("**/runtime/workflows/instances/workflow-execution-1/activity-executions/nested-boundary-execution-1/layout", route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify({
      workflowExecutionId: "workflow-execution-1",
      activityExecutionId: "nested-boundary-execution-1",
      artifactId: "workflow-artifact-1",
      sourceReferenceId: "nested-source-reference",
      selection: "ExecutedReference",
      boundaryOrigin: [{ kind: "TemplateBoundary", id: "nested-version-1" }],
      templateHash: "sha256:nested-v1",
      nodes: [{
        templateNodeId: "template-nested-write",
        authoredActivityId: "nested-write",
        executableNodeId: "nested-write",
        x: 80,
        y: 60,
        hasPinnedGeometry: true
      }],
      connections: [],
      nestedBoundaries: []
    })
  }));
  return state;
}

function reusableCatalogActivity(activityVersionId: string, version: string) {
  return {
    activityVersionId,
    activityTypeKey: "elsa.user.browser-graph-activity",
    version,
    category: "Browser tests",
    displayName: "Published browser activity",
    description: "A reusable activity boundary.",
    executionType: "sync",
    inputs: [],
    outputs: [],
    designFacets: [],
    available: true,
    authoringTemplate: {
      nodeId: "template-boundary",
      activityVersionId,
      inputs: [],
      outputs: [],
      structure: null
    }
  };
}

function boundaryInspection() {
  return {
    activityExecutionId: "boundary-execution-1",
    workflowExecutionId: "workflow-execution-1",
    executableNodeId: "invoice-boundary",
    authoredActivityId: "invoice-boundary",
    activityType: "Contoso.InvoiceEvaluator",
    activityTypeVersion: "2.0.0",
    status: "Completed",
    subStatus: null,
    executionSequence: 1,
    scheduledAt: "2026-07-17T10:00:00Z",
    startedAt: "2026-07-17T10:00:01Z",
    completedAt: "2026-07-17T10:00:02Z",
    firstCheckpointId: "checkpoint:start",
    lastCheckpointId: "checkpoint:complete",
    lastCommittedAt: "2026-07-17T10:00:02Z",
    provenance: {
      parentActivityExecutionId: null,
      schedulingActivityExecutionId: null,
      schedulingWorkflowExecutionId: "workflow-execution-1",
      branchId: null,
      iterationId: null,
      executionPathId: null,
      executionScopeId: "scope-invoice",
      schedulingCause: null,
      metadata: {}
    },
    outcomeNames: [],
    bookmarks: [],
    incidents: [],
    valueSnapshots: [],
    metadata: {},
    boundary: {
      kind: "ReusableActivity",
      definitionId: "activity-def-browser",
      definitionVersionId: "published-version-1",
      version: "2.0.0",
      templateHash: "sha256:invoice-v2",
      invocationOrigin: [{ kind: "TemplateBoundary", id: "published-version-1" }],
      executionScopeId: "scope-invoice",
      hasChildren: true,
      directChildCount: 2,
      committedDescendantCount: 2,
      aggregate: {
        status: "Completed",
        total: 2,
        scheduled: 0,
        running: 0,
        suspended: 0,
        completed: 2,
        faulted: 0,
        cancelled: 0,
        blockingIncidentCount: 0,
        retryCount: 0,
        lastExecutionSequence: 3
      },
      layoutAvailable: true
    }
  };
}

function descendantInspection() {
  const { boundary: _boundary, ...root } = boundaryInspection();
  return {
    ...root,
    activityExecutionId: "descendant-execution-1",
    executableNodeId: "invoice-write",
    authoredActivityId: "write",
    activityType: "Elsa.WriteLine",
    activityTypeVersion: "1",
    status: "Cancelling",
    completedAt: null,
    executionSequence: 3,
    attempt: {
      attemptNumber: 2,
      firstAttemptActivityExecutionId: "faulted-execution-1",
      previousAttemptActivityExecutionId: "faulted-execution-1",
      totalAttempts: 2
    },
    provenance: {
      ...root.provenance,
      parentActivityExecutionId: "boundary-execution-1",
      schedulingActivityExecutionId: "boundary-execution-1"
    },
    bookmarks: [{
      bookmarkId: "bookmark-attempt-2",
      resumeTargetId: "resume-target",
      stimulusType: "Message",
      stimulusHash: "sha256:message",
      createdAt: "2026-07-17T10:00:01Z",
      metadata: {}
    }],
    incidents: [{
      incidentId: "incident-attempt-2",
      severity: "Warning",
      status: "Observed",
      resolutionOutcome: { actionKind: "Cleanup", metadata: {} },
      failureType: "Cancellation",
      message: "Cancellation cleanup is still running.",
      createdAt: "2026-07-17T10:00:02Z",
      isBlocking: false,
      metadata: {}
    }],
    valueSnapshots: [
      browserEvidenceValue("Captured value", {
        state: "captured",
        snapshot: { kind: "string", preview: "visible" }
      }),
      browserEvidenceValue("Secret", {
        state: "captured",
        captureReason: "Protected by runtime diagnostics policy.",
        isSensitive: true,
        snapshot: { kind: "redacted", reason: "sensitive-name", displayName: "Redacted value" }
      }),
      browserEvidenceValue("Not captured value", {
        state: "notCaptured",
        captureMode: "None",
        captureReason: "Capture policy omitted this value."
      }),
      browserEvidenceValue("Capture failed value", {
        state: "captureFailed",
        failure: { code: "capture.failed", message: "Serializer failed." }
      }),
      browserEvidenceValue("Protected payload", {
        state: "captured",
        snapshot: {
          kind: "payloadReference",
          referenceKind: "blob",
          referenceId: "protected-reference",
          displayName: "Protected runtime payload",
          resolution: { canResolve: false, reason: "Separate authorization required." }
        }
      })
    ]
  };
}

function faultedAttemptInspection() {
  return {
    ...descendantInspection(),
    activityExecutionId: "faulted-execution-1",
    status: "Faulted",
    completedAt: "2026-07-17T10:00:01Z",
    executionSequence: 2,
    attempt: {
      attemptNumber: 1,
      firstAttemptActivityExecutionId: "faulted-execution-1",
      previousAttemptActivityExecutionId: null,
      totalAttempts: 2
    },
    bookmarks: [],
    incidents: [{
      incidentId: "incident-attempt-1",
      severity: "Error",
      status: "Blocking",
      resolutionOutcome: { actionKind: "Retry", metadata: {} },
      failureType: "Fault",
      message: "Original fault remains inspectable after retry.",
      createdAt: "2026-07-17T10:00:01Z",
      isBlocking: true,
      metadata: {}
    }],
    valueSnapshots: []
  };
}

function browserEvidenceValue(name: string, partial: Record<string, unknown>) {
  return {
    name,
    subject: "ActivityInput",
    captureMode: "DiagnosticSnapshot",
    capturedAt: "2026-07-17T10:00:01Z",
    captureReason: null,
    isSensitive: false,
    snapshot: null,
    failure: null,
    metadata: {},
    ...partial
  };
}

function nestedBoundaryInspection() {
  const root = boundaryInspection();
  return {
    ...root,
    activityExecutionId: "nested-boundary-execution-1",
    executableNodeId: "nested-boundary",
    authoredActivityId: "nested-boundary",
    activityType: "Contoso.NestedEvaluator",
    activityTypeVersion: "1.0.0",
    executionSequence: 5,
    provenance: {
      ...root.provenance,
      parentActivityExecutionId: "boundary-execution-1",
      schedulingActivityExecutionId: "boundary-execution-1",
      executionScopeId: "scope-nested"
    },
    boundary: {
      ...root.boundary,
      definitionId: "nested-definition",
      definitionVersionId: "nested-version-1",
      version: "1.0.0",
      templateHash: "sha256:nested-v1",
      invocationOrigin: [{ kind: "TemplateBoundary", id: "nested-version-1" }],
      executionScopeId: "scope-nested",
      directChildCount: 1,
      committedDescendantCount: 1,
      aggregate: {
        ...root.boundary.aggregate,
        total: 1,
        completed: 1,
        lastExecutionSequence: 4
      }
    }
  };
}

function hierarchyBrowserItem(
  activityExecutionId: string,
  executableNodeId: string,
  activityType: string,
  executionSequence: number
) {
  return {
    activityExecutionId,
    workflowExecutionId: "workflow-execution-1",
    executableNodeId,
    authoredActivityId: executableNodeId,
    activityType,
    activityTypeVersion: "1",
    status: "Completed",
    executionSequence,
    scheduledAt: "2026-07-17T10:00:01Z",
    relativeDepth: 1,
    outcomeNames: [],
    bookmarkCount: 0,
    incidentCount: 0,
    blockingIncidentCount: 0,
    metadata: {}
  };
}

function authoringApiCapabilities() {
  return { capabilities: [{ id: "elsa.api.activity-design", contractVersion: "1", links: [
    { rel: "activity-definitions", href: "design/activities/definitions" },
    { rel: "activity-authoring-capabilities", href: "design/activities/authoring-capabilities" },
    { rel: "activity-definition", href: "design/activities/definitions/{definitionId}", templated: true },
    { rel: "activity-definition-drafts", href: "design/activities/definitions/{definitionId}/drafts", templated: true },
    { rel: "activity-definition-versions", href: "design/activities/definitions/{definitionId}/versions", templated: true },
    { rel: "activity-definition-version", href: "design/activities/versions/{versionId}", templated: true },
    { rel: "activity-version-export", href: "design/activities/versions/{versionId}/export", templated: true },
    { rel: "activity-definition-draft", href: "design/activities/drafts/{draftId}", templated: true },
    { rel: "activity-version-candidate-validation", href: "design/activities/versions/{versionId}/candidate-validation", templated: true },
    { rel: "activity-draft-validation", href: "design/activities/drafts/{draftId}/validate", templated: true },
    { rel: "activity-draft-conflict-copies", href: "design/activities/drafts/{draftId}/conflict-copies", templated: true },
    { rel: "activity-draft-contract-proposals", href: "design/activities/drafts/{draftId}/contract-proposals", templated: true },
    { rel: "activity-draft-contract-proposals-apply", href: "design/activities/drafts/{draftId}/contract-proposals/apply", templated: true },
    { rel: "activity-catalog", href: "design/activities/catalog" }
  ] }, { id: "elsa.api.expressions", contractVersion: "1", links: [
    { rel: "expression-descriptors", href: "expressions/descriptors" }
  ] }, { id: "elsa.api.publishing", contractVersion: "1", links: [
    { rel: "activity-publication-preflight", href: "design/activities/drafts/{draftId}/publication-preflight", templated: true },
    { rel: "activity-publication", href: "design/activities/drafts/{draftId}/publish", templated: true },
    { rel: "activity-publication-receipt", href: "design/activities/publications/{idempotencyKey}", templated: true },
    { rel: "activity-draft-test-run-dispatch", href: "publishing/activity-drafts/{draftId}/test-runs", templated: true },
    { rel: "activity-version-test-run-dispatch", href: "publishing/activity-versions/{versionId}/test-runs", templated: true },
    { rel: "activity-draft-test-run-status", href: "publishing/activity-test-runs/{testRunId}", templated: true },
    { rel: "activity-draft-test-run-idempotency-status", href: "publishing/activity-drafts/{draftId}/test-runs/idempotency/{idempotencyKey}", templated: true },
    { rel: "activity-version-test-run-idempotency-status", href: "publishing/activity-versions/{versionId}/test-runs/idempotency/{idempotencyKey}", templated: true },
    { rel: "activity-draft-test-run-cancel", href: "publishing/activity-test-runs/{testRunId}/cancel", templated: true }
  ] }, { id: "elsa.api.runtime", contractVersion: "1", links: [
    { rel: "activity-executions", href: "runtime/workflows/instances/{workflowExecutionId}/activity-executions", templated: true },
    { rel: "activity-execution", href: "runtime/workflows/instances/{workflowExecutionId}/activity-executions/{activityExecutionId}", templated: true }
  ] }] };
}

function authoringCapabilities() {
  return {
    contractSchemaVersions: ["1"],
    activityTypeKeyRules: { serverGenerated: true, allowsPreCreationOverride: true, immutable: true, prefix: "elsa.user", pattern: "^elsa\\.user(?:\\.[a-z0-9]+(?:-[a-z0-9]+)*)+$", maximumLength: 96, collisionScope: "tenantId + activityTypeKey" },
    providers: [{ providerKey: "elsa.activity-graph", displayName: "Activity Graph", manifestSchemas: [{ schemaVersion: "1", isAuthorable: true, migratableFromSchemaVersions: ["1"] }], requiredOutcomes: [{ referenceKey: "done", name: "Done", isEmitted: true, description: null }] }],
    types: [{
      alias: "String",
      displayName: "Text",
      category: "Primitives",
      defaultEditor: "text",
      supportedCollectionKinds: ["Single"],
      supportsDurability: true,
      compatibleStorageDriverKeys: ["elsa.json"]
    }], storageDriverKeys: ["elsa.json"], snapshotFingerprint: "sha256:browser"
  };
}

function authoringDefinition() {
  return { definitionId: "activity-def-browser", activityTypeKey: "elsa.user.browser-graph-activity", tenantId: "browser-tenant", category: "Browser tests", displayName: "Browser graph activity", description: null, contentAuthority: { kind: "design", authorityKey: "elsa.activity-design", sourceId: null }, forkedFrom: null, headVersionId: null, recommendedVersionId: null };
}

function authoringManagementDefinition(state: { headVersionId: string | null; recommendedVersionId: string | null; appliedPublications: number; draftsById: Map<string, ReturnType<typeof authoringDraft>> }) {
  const definition = { ...authoringDefinition(), headVersionId: state.headVersionId, recommendedVersionId: state.recommendedVersionId };
  const reference = state.headVersionId ? { versionId: state.headVersionId, version: state.appliedPublications === 1 ? "2.0.0" : "3.4.5", lifecycle: "Active", providerKey: "elsa.activity-graph", providerSchemaVersion: "1" } : null;
  const recommendation = state.recommendedVersionId ? { versionId: state.recommendedVersionId, version: "2.0.0", lifecycle: "Active", providerKey: "elsa.activity-graph", providerSchemaVersion: "1" } : null;
  const draftCount = [...state.draftsById.values()].filter(draft => draft.status === "active").length;
  return { definition, lifecycle: { draftCount, versionCount: state.appliedPublications, head: reference, recommendation }, actions: [{ action: "create-draft", allowed: true }], updatedAt: "2026-07-17T10:00:00Z" };
}

function browserPublicationPreflight(revision: number, headVersionId: string | null, invalid: boolean, draftId = "activity-draft-browser") {
  const first = headVersionId === null;
  return {
    draftId,
    draftRevision: revision,
    definitionId: "activity-def-browser",
    definitionHeadVersionId: headVersionId,
    hasBaseline: !first,
    reviewToken: `sha256:review-${revision}-${headVersionId ?? "first"}`,
    isPublishable: !invalid,
    minimumVersion: first ? "1.0.0" : "2.1.0",
    validVersions: [first ? "1.0.0" : "2.1.0"],
    diff: { compatibility: "Compatible", requiredBump: first ? "Minor" : "Patch", behaviorChanged: true, summary: { breaking: 0, additive: 1, nonBehavioral: 0, warnings: 0 } },
    impactFirstChanges: [{
      changeId: "provider-protected",
      area: "Provider",
      kind: "provider.secret-rotated",
      subject: { memberKind: null, referenceKey: null, dependencyVersionId: null, occurrenceId: null },
      before: { redacted: true, value: "raw-protected-provider-value" },
      after: { kind: "Redacted", value: "raw-protected-provider-value" },
      impact: "Additive",
      requiredBump: "Minor",
      message: "Protected provider configuration changed."
    }],
    dependencies: [],
    provider: { kind: "Provider", key: "elsa.activity-graph", schemaVersion: "1", status: invalid ? "Unavailable" : "Available", supportedSchemaVersions: invalid ? [] : ["1"] },
    storage: [],
    runtime: [{ kind: "Runtime", key: "elsa.activity-graph", schemaVersion: "1", status: invalid ? "Missing" : "Available", supportedSchemaVersions: invalid ? [] : ["1"] }],
    diagnostics: invalid ? [{ code: "activity.runtime.consumer-missing", severity: "Error", message: "Required Runtime consumer is missing.", subject: { kind: "ActivityDraft", id: draftId, revision }, location: null, remediation: "Install Runtime support.", metadata: {} }] : []
  };
}

function browserPublicationReceipt(idempotencyKey: string, version: string, revision: number, expectedHeadVersionId: string | null, reviewToken: string, versionId: string, draftId = "activity-draft-browser") {
  return {
    idempotencyKey,
    status: "Applied",
    draftId,
    expectedDraftRevision: revision,
    expectedDefinitionHeadVersionId: expectedHeadVersionId,
    reviewToken,
    requestedVersion: version,
    outcome: {
      definitionId: "activity-def-browser",
      definitionVersionId: versionId,
      draftId,
      version,
      templateId: `template-${versionId}`,
      templateHash: `sha256:${versionId}`,
      sourceReferenceId: `source-${versionId}`,
      publishedAt: "2026-07-17T11:00:00Z"
    },
    errorCode: null,
    diagnostics: [],
    updatedAt: "2026-07-17T11:00:00Z"
  };
}

async function createBrowserActivity(page: Page, theme = "light") {
  await page.goto(`/?mode=activity-definitions&theme=${theme}`);
  await page.locator(".studio-page-header").getByRole("button", { name: "New activity definition" }).click();
  await page.getByRole("textbox", { name: "Display name" }).fill("Published browser activity");
  await selectSequenceComposition(page);
  await page.getByRole("button", { name: "Create" }).click();
  await expectSavedRevision(page, 1, 15_000);
  await openAdvancedDetails(page);
}

async function openEditorHistory(page: Page) {
  await openMoreActions(page);
  const history = page.locator(".ad-authoring-history");
  await history.locator(":scope > summary").click();
  await expect(history).toHaveJSProperty("open", true);
  return history;
}

async function openEditorDetails(page: Page) {
  const history = await openEditorHistory(page);
  await history.getByRole("button", { name: "Details", exact: true }).click();
}

async function openMoreActions(page: Page) {
  const details = page.locator("details.ad-authoring-more-actions");
  await expect(details).toBeVisible();
  if (await details.evaluate(element => (element as HTMLDetailsElement).open)) return;
  await details.locator(":scope > summary").click();
  await expect(details).toHaveJSProperty("open", true);
}

async function openAdvancedDetails(page: Page) {
  const details = page.locator("details.ad-authoring-advanced, details.ad-technical-disclosure").first();
  if (await details.evaluate(element => element.classList.contains("ad-authoring-advanced"))) await openMoreActions(page);
  await expect(details).toBeVisible();
  if (await details.evaluate(element => (element as HTMLDetailsElement).open)) return;
  await details.locator("summary").click();
  await expect(details).toHaveJSProperty("open", true);
}

async function expectSavedRevision(page: Page, revision: number, timeout = 15_000) {
  await expect(page.locator(".ad-draft-context").getByRole("status", { name: "Saved", exact: true })).toHaveText("Saved", { timeout });
  const details = page.locator("details.ad-authoring-advanced");
  const moreActions = page.locator("details.ad-authoring-more-actions");
  const moreActionsWereOpen = await moreActions.count() > 0 && await moreActions.evaluate(element => (element as HTMLDetailsElement).open);
  const wasOpen = await details.evaluate(element => (element as HTMLDetailsElement).open);
  if (!wasOpen) await openAdvancedDetails(page);
  const savedRevision = page.locator(".ad-authoring-identity dt").filter({ hasText: "Saved revision" }).locator("..").locator("dd");
  await expect(savedRevision).toHaveText(String(revision), { timeout });
  if (!wasOpen) {
    await details.locator("summary").click();
    await expect(details).toHaveJSProperty("open", false);
  }
  if (await moreActions.count() && !moreActionsWereOpen && await moreActions.evaluate(element => (element as HTMLDetailsElement).open)) {
    await moreActions.locator(":scope > summary").click();
    await expect(moreActions).toHaveJSProperty("open", false);
  }
}

async function selectSequenceComposition(page: Page) {
  await page.locator("label.wf-root-card").filter({ has: page.getByRole("radio", { name: "Sequence" }) }).click();
}

async function addPaletteActivity(page: Page, name: string) {
  await page.getByRole("searchbox", { name: "Search activity palette" }).fill(name);
  await page.getByRole("treeitem").filter({ hasText: name }).click();
}

async function selectSequenceStep(page: Page, name: string) {
  await page.locator(".wf-sequence-step").filter({ hasText: name }).click();
}

function authoringDraftSummary(draft: ReturnType<typeof authoringDraft>) {
  return { draftId: draft.draftId, definitionId: draft.definitionId, revision: draft.revision, sourceVersionId: null, status: "active", providerKey: draft.provider.providerKey, providerSchemaVersion: draft.provider.schemaVersion, updatedAt: draft.updatedAt, presentationLabel: draft.presentationLabel };
}

function authoringDraft(draftId: string, revision: number, payload: unknown) {
  return {
    draftId,
    definitionId: "activity-def-browser",
    tenantId: "browser-tenant",
    revision,
    sourceVersionId: null as string | null,
    status: "active",
    contract: {
      contractSchemaVersion: "1",
      inputs: [] as ReturnType<typeof browserContractInput>[],
      outputs: [] as unknown[],
      outcomes: [{ referenceKey: "done", name: "Done", isEmitted: true, description: null }]
    },
    provider: { providerKey: "elsa.activity-graph", schemaVersion: "1", manifestFingerprint: `sha256:${revision}`, payload },
    layout: [] as unknown[],
    activityPresentation: [] as unknown[],
    validation: null,
    createdAt: "2026-07-17T10:00:00Z",
    updatedAt: "2026-07-17T10:00:00Z",
    presentationLabel: null as string | null
  };
}

function browserContractInput() {
  return {
    referenceKey: "currency",
    name: "Currency",
    displayName: "Currency",
    description: null,
    category: null,
    order: 0,
    uiHint: null,
    uiSpecifications: null,
    type: { alias: "String", collectionKind: "Single" },
    isRequired: false,
    default: null as { syntax: string; value: string } | null,
    storageDriverKey: "elsa.json",
    durability: "Required"
  };
}

function browserActivityTestRun(
  ordinal: number,
  status: string,
  expired = false,
  draftRevision = 1,
  sourceVersionId: string | null = null,
  includePublishedResult = true
) {
  const hasExecution = ["Running", "Suspended", "Completed", "Faulted", "Cancelled"].includes(status);
  const terminal = ["Completed", "Faulted", "Cancelled", "DispatchRejected", "ValidationRejected"].includes(status);
  return {
    testRunId: `activity-test-run-${"9".repeat(48)}-${ordinal}`,
    draftId: sourceVersionId ? "" : "activity-draft-browser",
    draftRevision,
    sourceVersionId,
    ...(sourceVersionId && includePublishedResult ? browserPublishedActivityResult(status, expired, terminal) : {}),
    artifactId: status === "ValidationRejected" ? null : `wrapper-artifact-${"a".repeat(48)}-${ordinal}`,
    sourceReferenceId: status === "ValidationRejected" ? null : `source-reference-${"b".repeat(48)}-${ordinal}`,
    workflowExecutionId: `workflow-execution-${"c".repeat(48)}`,
    outerActivityExecutionId: hasExecution ? `outer-activity-${"d".repeat(48)}-${ordinal}` : null,
    status,
    commandDispatchStatus: status === "ValidationRejected" ? null : status === "DispatchRejected" ? "Rejected" : "Accepted",
    reason: null,
    failure: status === "DispatchRejected" ? {
      kind: "RuntimeDispatch",
      code: "runtime.dispatch.denied",
      message: "Runtime policy rejected this dispatch.",
      diagnostics: []
    } : status === "ValidationRejected" ? {
      kind: "Validation",
      code: "activity.test-run.required-input",
      message: "A required activity input has no value or default.",
      diagnostics: []
    } : null,
    expiration: {
      sourceReferenceExpiresAt: "2026-07-19T12:30:00Z",
      sourceReferenceExpired: expired,
      sourceReferenceRetained: !expired,
      evidenceRetention: "RetainedUntilRuntimeEvidenceDeletion",
      evidenceExpiresAt: expired ? "2026-07-19T12:35:00Z" : null,
      evidenceRetained: !expired && hasExecution,
      runExpiresAt: null,
      runStillActive: !terminal && hasExecution,
      receiptExpiresAt: "2026-07-26T12:00:00Z"
    },
    cancellation: {
      capabilityAdvertised: true,
      available: !terminal && status !== "DispatchRejected",
      status: terminal ? "Terminal" : "Available",
      reason: null
    },
    requestedAt: "2026-07-19T12:00:00Z",
    updatedAt: "2026-07-19T12:00:01Z"
  };
}

function browserPublishedActivityResult(status: string, expired: boolean, terminal: boolean) {
  if (status === "Completed") {
    if (expired) return { resultStatus: "Expired" };
    return {
      resultStatus: "Available",
      outputs: { greeting: "Hello from the committed result!" },
      outcome: "Greeted"
    };
  }
  return { resultStatus: terminal ? "Failed" : "Pending" };
}

function initialGraphPayload() { return { rootActivity: { nodeId: "root", activityVersionId: "", inputs: [], outputs: [], structure: null }, variables: [], outputMappings: [] }; }
function catalogActivity(activityVersionId: string, displayName: string) {
  const activityTypeKey = `Elsa.${displayName.replaceAll(" ", "")}`;
  return { activityVersionId, activityTypeKey, version: "1.0.0", category: "Primitives", displayName, description: null, executionType: "sync", inputs: [], outputs: [], designFacets: [], available: true, authoringTemplate: { nodeId: "template", activityVersionId, inputs: [], outputs: [], structure: null } };
}

for (const theme of ["light", "dark"]) for (const width of [390, 1440]) {
  test(`compact Activity Definitions disclose details without expanding the row (${theme}, ${width})`, async ({ page, context }, info) => {
    await context.grantPermissions(["clipboard-read", "clipboard-write"]);
    await mockActivityDefinitions(page);
    await page.setViewportSize({ width, height: 900 });
    await page.goto(`/?mode=activity-definitions&theme=${theme}`);
    const row = page.getByRole("row", { name: "Open Activity Definition Invoice evaluator", exact: true });
    const bounds = (await row.boundingBox())!;
    expect(bounds.height).toBeLessThanOrEqual(64);
    const header = page.locator(".ad-collection-head");
    const alignment = await row.evaluate((element) => {
      const heading = element.parentElement!.querySelector(".ad-collection-head")!;
      const cells = [...element.children].map(cell => cell.getBoundingClientRect());
      const columns = [...heading.children].map(cell => cell.getBoundingClientRect());
      return cells.map((cell, index) => ({
        leftGap: Math.abs(cell.left - columns[index].left),
        rowTopGap: Math.abs(cell.top - cells[0].top),
        headerBottom: columns[index].bottom,
        rowTop: element.getBoundingClientRect().top
      }));
    });
    await expect(header.getByRole("columnheader")).toHaveText(["Activity", "Definition ID", "Provider", "Identifiers", "State", "Updated", "Actions"]);
    for (const column of alignment) {
      expect(column.leftGap).toBeLessThanOrEqual(1);
      expect(column.rowTopGap).toBeLessThanOrEqual(16);
      expect(column.headerBottom).toBeLessThanOrEqual(column.rowTop);
    }
    await row.hover();
    await page.screenshot({ path: info.outputPath("activity-row-hover.png") });
    await row.focus();
    await page.keyboard.press("Tab");
    await page.keyboard.press("Shift+Tab");
    await expect(row).toBeFocused();
    await page.screenshot({ path: info.outputPath("activity-row-focus.png") });
    await expect(row.getByText("Finance", { exact: true })).toHaveCount(0);
    await expect(row.getByText("Evaluates invoice policy.", { exact: true })).toHaveCount(0);
    await row.getByRole("button", { name: "Copy Definition ID", exact: true }).click();
    await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toBe("definition-1");
    const trigger = row.getByRole("button", { name: "Identifiers for Invoice evaluator", exact: true });
    await trigger.click();
    const dialog = page.getByRole("dialog", { name: "Activity Definition identifiers for Invoice evaluator", exact: true });
    await expect(dialog).toContainText("Category: Finance");
    await expect(dialog).toContainText("Evaluates invoice policy.");
    await expect(dialog).toContainText("Contoso.InvoiceEvaluator");
    expect((await row.boundingBox())!.height).toBe(bounds.height);
    await page.screenshot({ path: `/tmp/clean-activities-${theme}-${width}.png` });
    await page.keyboard.press("Escape");
    await expect(trigger).toBeFocused();
    expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(0);
    await expect(page).not.toHaveURL(/definition=/);
  });
}

test("published state stays inside its column regardless of stylesheet order", async ({ page }) => {
  const current = definition();
  await mockActivityDefinitions(page, route => route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(pageOf([{
    ...current, definition: { ...current.definition, recommendedVersionId: null }, lifecycle: { ...current.lifecycle, recommendation: null }
  }])) }));
  await page.setViewportSize({ width: 390, height: 900 });
  await page.goto("/?mode=activity-definitions");
  const row = page.getByRole("row", { name: "Open Activity Definition Invoice evaluator", exact: true });
  await expect(row).toBeVisible();
  // Lazy routes can load shared styles in either order; the compact table must work in both.
  await page.evaluate(() => {
    const style = document.querySelector('style[data-vite-dev-id$="/cleanListTables.css"]');
    if (!style) throw new Error("Compact table stylesheet was not loaded");
    document.head.appendChild(style);
  });
  await row.locator('[data-label="Updated"]').scrollIntoViewIfNeeded();
  const state = row.locator('[data-label="State"]');
  const stateBox = (await state.boundingBox())!;
  const updatedBox = (await row.locator('[data-label="Updated"]').boundingBox())!;
  const noteBox = (await state.getByText("No recommended version", { exact: true }).boundingBox())!;
  expect(noteBox.x + noteBox.width).toBeLessThanOrEqual(stateBox.x + stateBox.width + 1);
  expect(noteBox.x + noteBox.width).toBeLessThan(updatedBox.x);
  expect((await row.boundingBox())!.height).toBeLessThanOrEqual(64);
});

for (const width of [320, 1440, 2552]) for (const theme of ["light", "dark"]) {
  test(`Activity collection disclosure controls match adjacent controls at ${width}px ${theme}`, async ({ page }, testInfo) => {
    await mockActivityDefinitions(page, route => route.fulfill({ json: pageOf([]) }));
    await page.setViewportSize({ width, height: 1000 });
    await page.goto(`/?mode=activity-definitions&theme=${theme}`);
    await expect(page.getByRole("heading", { name: "No designed activities yet", exact: true })).toBeVisible();
    const refresh = page.getByRole("button", { name: /^Refresh(?: activity definitions?)?$/i });
    const tools = page.locator(".ad-tools-disclosure > summary");
    const advanced = page.locator(".ad-advanced-filters > summary");
    expect((await tools.boundingBox())!.height).toBe((await refresh.boundingBox())!.height);
    expect((await advanced.boundingBox())!.height).toBe((await page.getByRole("searchbox", { name: "Search", exact: true }).locator("..").boundingBox())!.height);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await page.screenshot({ path: testInfo.outputPath("activity-collection.png"), fullPage: true });
  });
}
