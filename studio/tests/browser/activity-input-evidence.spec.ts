import { expect, test, type Page } from "@playwright/test";
import axe from "axe-core";

async function mockInputEvidence(page: Page, longText = "", outputEvidence: "none" | "uniform" | "mixed" = "none") {
  await page.route("**/capabilities", route => route.fulfill({ json: { capabilities: [{
    id: "elsa.api.runtime", contractVersion: "1", links: [
      { rel: "activity-execution", href: "evidence-inspection/{workflowExecutionId}/{activityExecutionId}", templated: true },
      { rel: "activity-execution-value-payload", href: "evidence-payload/{evidenceId}", templated: true }
    ]
  }] } }));
  const values: Record<string, unknown> = { policy: "POL-1042", premium: 1250.75, notes: longText, token: "HIDDEN_RUNTIME_VALUE",
    customer: { name: "Alex Morgan", email: "alex@example.com", address: "12 Harbour Street, Rotterdam, the Netherlands", segment: "Renewals with a multi-year discount" },
    total: 42, response: { status: "Accepted", reference: "INV-1042" } };
  const snapshot = (inputKey: string, name: string, extra: Record<string, unknown> = {}) => ({
    inputKey, name, subject: "ActivityInput", evidenceId: inputKey, captureMode: "Payload", accessState: "resolutionAvailable",
    captureReason: "Recorded by the workflow's settings.", capturedAt: "2026-10-04T10:00:00Z", isSensitive: false, metadata: {}, ...extra
  });
  const outputSnapshots = outputEvidence !== "none" ? [
    snapshot("total", "Total", { subject: "ActivityOutput", type: { typeName: "System.Decimal" } }),
    snapshot("response", "Response", { subject: "ActivityOutput", type: { typeName: "System.Object" },
      ...(outputEvidence === "mixed" ? { captureMode: "MetadataOnly", accessState: "unavailable", captureReason: "Only the type was recorded." } : {}) })
  ] : [];
  await page.route("**/evidence-inspection/**", route => route.fulfill({ json: {
    activityExecutionId: "renewal-execution", workflowExecutionId: "renewal-run",
    outcomeNames: outputEvidence !== "none" ? ["Succeeded", "NeedsReview"] : [],
    valueSnapshots: [
      snapshot("policy", "PolicyReference"), snapshot("premium", "Premium"), snapshot("customer", "Customer"), snapshot("notes", "Notes"),
      snapshot("token", "Token", { isSensitive: true }),
      snapshot("discount", "Discount", { captureMode: "MetadataOnly", accessState: "unavailable", captureReason: "The discount rate was not recorded." }),
      ...outputSnapshots
    ]
  } }));
  await page.route("**/evidence-payload/*", route => {
    const evidenceId = new URL(route.request().url()).pathname.split("/").at(-1)!;
    return route.fulfill({ json: { evidenceId, payload: values[evidenceId] } });
  });
}

test("mixed capture modes keep names readable in a narrow inspector", async ({ page }) => {
  await mockInputEvidence(page, "", "mixed");
  await page.setViewportSize({ width: 360, height: 1000 });
  await page.goto("/?mode=input-evidence&theme=dark");
  await page.getByRole("button", { name: "Select activity" }).click();

  const inspector = page.getByRole("complementary", { name: "Run details" });
  await inspector.getByRole("tab", { name: "Outputs", exact: true }).click();
  const outputs = page.locator(".wf-instance-section").filter({ has: page.getByRole("heading", { name: /Outputs/ }) });
  await expect(outputs.locator(".wf-runtime-evidence-heading .wf-runtime-capture-mode")).toHaveText("Mixed capture modes");
  for (const name of ["Total", "Response"]) {
    const row = outputs.locator(".wf-runtime-input").filter({ hasText: name });
    const label = row.locator("header strong");
    await expect(label).toBeVisible();
    const size = await label.evaluate(element => ({ width: element.clientWidth, contentWidth: element.scrollWidth }));
    expect(size.width).toBeGreaterThan(0);
    expect(size.width).toBeGreaterThanOrEqual(size.contentWidth);
    await expect(row.locator("header .wf-runtime-capture-mode")).toHaveCount(1);
  }
  expect(await inspector.evaluate(element => element.scrollWidth - element.clientWidth)).toBeLessThanOrEqual(1);
});

for (const theme of ["light", "dark"]) {
  test(`outputs and outcomes stay compact and keyboard-disclosable in ${theme} theme`, async ({ page }) => {
    await mockInputEvidence(page, "", "uniform");

    for (const width of [1440, 360]) {
      await page.setViewportSize({ width, height: 1000 });
      await page.goto(`/?mode=input-evidence&theme=${theme}`);
      if (width < 1000) await page.getByRole("button", { name: "Select activity" }).click();

      const inspector = page.getByRole("complementary", { name: "Run details" });
      await expect(inspector).toBeVisible();
      const tabs = inspector.getByRole("tablist", { name: "Activity execution details", exact: true });
      const overviewTab = tabs.getByRole("tab", { name: "Overview", exact: true });
      const inputsTab = tabs.getByRole("tab", { name: "Inputs", exact: true });
      const outputsTab = tabs.getByRole("tab", { name: "Outputs", exact: true });
      await expect(overviewTab).toHaveAttribute("aria-selected", "true");
      await overviewTab.focus();
      await page.keyboard.press("ArrowRight");
      await expect(inputsTab).toBeFocused();
      await expect(inputsTab).toHaveAttribute("aria-selected", "true");
      await expect(inspector.getByText("Policy reference", { exact: true })).toBeVisible();
      await page.keyboard.press("ArrowRight");
      await expect(outputsTab).toBeFocused();
      await expect(outputsTab).toHaveAttribute("aria-selected", "true");

      const outputs = page.locator(".wf-instance-section").filter({ has: page.getByRole("heading", { name: /Outputs/ }) });
      const outputRows = outputs.locator(".wf-runtime-input");
      const total = outputRows.filter({ hasText: "Total" });
      const response = outputRows.filter({ hasText: "Response" });

      await expect(total.locator(".wf-runtime-input-value")).toHaveText("42");
      await expect(total.locator("header strong")).toHaveCSS("text-transform", "none");
      await expect(total.locator("header span small")).toHaveCSS("text-transform", "none");
      await expect(total.locator("header")).toHaveCSS("border-bottom-width", "0px");
      await expect(total.locator("header")).toHaveCSS("padding-bottom", "0px");
      await expect(outputs.locator(".wf-runtime-evidence-heading .wf-runtime-capture-mode")).toHaveText("Payload");
      await expect(outputs.locator(".wf-runtime-capture-mode")).toHaveCount(1);

      await expect(response.locator("pre")).toBeHidden();
      await response.locator(".wf-runtime-input-value-details > summary").focus();
      await page.keyboard.press("Enter");
      await expect(response.locator("pre")).toContainText("Accepted");

      await outputsTab.press("Home");
      await expect(overviewTab).toBeFocused();
      await expect(overviewTab).toHaveAttribute("aria-selected", "true");
      const outcomes = page.locator(".wf-instance-section").filter({ has: page.getByRole("heading", { name: /Outcomes/ }) });
      await expect(outcomes.getByText("Succeeded", { exact: true })).toBeVisible();
      await expect(outcomes.getByText("NeedsReview", { exact: true })).toBeVisible();
      await expect(outcomes.getByRole("listitem")).toHaveCount(2);
      await expect(outcomes.getByText("Outcome", { exact: true })).toHaveCount(0);

      expect(await inspector.evaluate(element => element.scrollWidth - element.clientWidth)).toBeLessThanOrEqual(1);
      expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(1);

      await outputsTab.click();
      if (width === 1440) {
        const workbench = page.getByTestId("run-workbench");
        await expect(workbench).toHaveAttribute("data-layout-mode", "desktop");
        await page.getByRole("button", { name: "Maximize run details panel" }).click();
        await expect(page.getByRole("button", { name: "Restore run details panel" })).toBeVisible();
        await expect(workbench).toHaveClass(/inspector-maximized/);
        await expect(total.locator(".wf-runtime-input-value")).toHaveText("42");
        expect(await inspector.evaluate(element => element.scrollWidth - element.clientWidth)).toBeLessThanOrEqual(1);
        expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(1);

        await page.addScriptTag({ content: axe.source });
        const violations = await page.evaluate(async () => {
          const root = document.querySelector('[aria-label="Run details"]');
          if (!root) return [{ id: "missing-run-details", impact: "critical", help: "Run details inspector is missing." }];
          const result = await window.axe.run(root, { resultTypes: ["violations"] });
          return result.violations
            .filter(violation => violation.impact === "critical" || violation.impact === "serious")
            .map(({ id, impact, help }) => ({ id, impact, help }));
        });
        await test.info().attach("activity-evidence-axe-critical-serious.json", {
          body: JSON.stringify(violations, null, 2),
          contentType: "application/json"
        });
        expect(violations).toEqual([]);
        await page.getByRole("button", { name: "Restore run details panel" }).click();
        await expect(workbench).not.toHaveClass(/inspector-maximized/);
      }
    }
  });
}

for (const theme of ["light", "dark"]) {
  test(`compact input values lead and technical details work with the keyboard in ${theme} mode`, async ({ page }) => {
    await mockInputEvidence(page);
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.goto(`/?mode=input-evidence&theme=${theme}`);
    await page.getByRole("tab", { name: "Inputs", exact: true }).click();
    const policy = page.locator(".wf-input-inspection-row").filter({ hasText: "Policy reference" });
    await expect(policy).toHaveCSS("display", "block");
    await expect(policy.locator(".wf-input-inspection-value")).toHaveText("POL-1042");
    await expect(policy.getByRole("heading", { name: "Authored source" })).toBeHidden();
    await expect(page.getByText("Paired evidence")).toHaveCount(0);
    await expect(page.getByText("HIDDEN_RUNTIME_VALUE")).toHaveCount(0);
    await expect(page.getByText("HIDDEN_SOURCE_VALUE")).toHaveCount(0);
    await expect(page.getByText("The discount rate was not recorded.", { exact: false })).toBeVisible();
    await expect(page.locator(".wf-input-inspection-value").filter({ hasText: '""' })).toBeVisible();
    const customer = page.locator(".wf-input-inspection-value").filter({ hasText: "Alex Morgan" });
    await expect(customer.locator("pre")).toBeHidden();
    await customer.locator("summary").click();
    await expect(customer.locator("pre")).toBeVisible();
    await customer.locator("summary").click();
    const disclosure = policy.getByRole("button", { name: "Technical details for Policy reference", exact: true });
    await expect(disclosure).toHaveAttribute("aria-expanded", "false");
    await expect(page.getByText("Source & diagnostics", { exact: true })).toHaveCount(0);
    await disclosure.focus();
    await page.keyboard.press("Enter");
    await expect(disclosure).toHaveAttribute("aria-expanded", "true");
    await expect(policy.getByRole("heading", { name: "Authored source" })).toBeVisible();
    await expect(policy.getByText("Payload", { exact: true })).toBeVisible();
    await expect(policy.locator(".wf-input-inspection-value")).toHaveText("POL-1042");
    await page.keyboard.press("Tab");
    await expect(policy.locator(".wf-input-inspection-source details > summary")).toBeFocused();
    await page.keyboard.press("Escape");
    await expect(disclosure).toBeFocused();
    await expect(disclosure).toHaveAttribute("aria-expanded", "false");
    await expect(policy.getByRole("heading", { name: "Authored source" })).toBeHidden();
    await page.keyboard.press("Space");
    await expect(policy.getByRole("heading", { name: "Authored source" })).toBeVisible();
    await page.keyboard.press("Space");
    await expect(policy.getByRole("heading", { name: "Authored source" })).toBeHidden();
  });
}

for (const theme of ["light", "dark"]) {
  test(`input data wraps within narrow inspectors without horizontal scrolling in ${theme} theme`, async ({ page }) => {
    await mockInputEvidence(page);
    for (const width of [320, 390, 700, 1200]) {
      await page.setViewportSize({ width, height: 900 });
      await page.goto(`/?mode=input-evidence&theme=${theme}`);
      if (width < 1000) await page.getByRole("button", { name: "Select activity" }).click();
      const inspector = page.getByRole("complementary", { name: "Run details" });
      await expect(inspector).toBeVisible();
      await inspector.getByRole("tab", { name: "Inputs", exact: true }).click();
      await expect(page.locator(".wf-input-inspection-value").filter({ hasText: "POL-1042" })).toBeVisible();
      const row = page.locator(".wf-input-inspection-row").filter({ hasText: "Premium" });
      const source = row.getByRole("button", { name: "Technical details for Premium", exact: true });
      const bounds = await source.boundingBox();
      const rowBounds = await row.boundingBox();
      expect(bounds).not.toBeNull();
      expect(rowBounds).not.toBeNull();
      expect(bounds!.width).toBeGreaterThanOrEqual(24);
      expect(bounds!.x).toBeGreaterThanOrEqual(rowBounds!.x);
      expect(bounds!.x + bounds!.width).toBeLessThanOrEqual(rowBounds!.x + rowBounds!.width);
      async function captureVisibleInputs(state: string) {
        if (width !== 320 && width !== 390) return;
        await row.scrollIntoViewIfNeeded();
        await test.info().attach(`compact-inputs-${theme}-${width}-${state}.png`, {
          body: await page.screenshot({ fullPage: true }), contentType: "image/png"
        });
        await test.info().attach(`compact-inputs-${theme}-${width}-${state}.aria.yml`, {
          body: await inspector.ariaSnapshot(), contentType: "text/yaml"
        });
      }
      await captureVisibleInputs("closed");
      await source.click();
      await expect(page.getByText("variables.annualPremium * 1.05", { exact: true })).toBeVisible();
      expect(await inspector.evaluate(element => element.scrollWidth - element.clientWidth)).toBeLessThanOrEqual(1);
      expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(1);
      await captureVisibleInputs("open");
    }
  });
}

test("long captured text expands separately from source diagnostics", async ({ page }) => {
  const text = "Renewal terms\n" + "Confirm coverage before processing. ".repeat(20);
  await mockInputEvidence(page, text);
  await page.setViewportSize({ width: 1200, height: 1000 });
  await page.goto("/?mode=input-evidence");
  await page.getByRole("tab", { name: "Inputs", exact: true }).click();
  const notes = page.locator(".wf-input-inspection-row").filter({ hasText: "Notes" });
  await expect(notes.locator(".wf-runtime-input-value-details pre")).toBeHidden();
  await notes.locator(".wf-runtime-input-value-details > summary").click();
  await expect(notes.locator(".wf-runtime-input-value-details pre")).toHaveText(text);
  await expect(notes.getByRole("heading", { name: "Authored source" })).toBeHidden();
  expect(await notes.evaluate(element => element.scrollWidth - element.clientWidth)).toBeLessThanOrEqual(1);
});
