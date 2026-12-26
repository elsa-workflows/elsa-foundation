import { expect, test, type Page } from "@playwright/test";
import { chooseFieldAction, fieldMenu } from "../fieldMenu";
import { inspectorTab } from "../workflowEditor";
import { mockGraphAuthoring } from "./graphAuthoringMocks";

test("Activity Definition graph authoring shares the designer without workflow lifecycle UI", async ({ page }) => {
  const requests = await mockGraphAuthoring(page);
  await page.goto("/?mode=activity-definition-graph-authoring&theme=dark&bindings=empty");

  await expect(page.getByRole("heading", { name: "Browser graph activity" })).toBeVisible();
  await page.locator("[data-graph-node-id='write-line-1']").click();
  for (const name of ["Inputs", "Outputs", "Settings"]) await expect(inspectorTab(page, name)).toBeVisible();
  await expect(page.getByRole("button", { name: /Publish|Deploy|Instances|Triggers|Schedule/i })).toHaveCount(0);

  await openMenu(page, "New activity definition");
  const create = page.getByRole("dialog", { name: "New activity definition" });
  await expect(create.getByText("Implementation type")).toHaveCount(0);
  await create.getByRole("textbox", { name: "Display name" }).fill("Payment decision");
  const category = create.getByRole("combobox", { name: "Category" });
  await category.fill("Financial controls");
  const flowchartRadio = create.getByRole("radio", { name: "Flowchart" });
  const sequenceRadio = create.getByRole("radio", { name: "Sequence" });
  const rootCardFor = (radio: typeof flowchartRadio) => radio.locator("xpath=ancestor::label[contains(concat(' ', normalize-space(@class), ' '), ' wf-root-card ')]");
  const flowchartCard = rootCardFor(flowchartRadio);
  const sequenceCard = rootCardFor(sequenceRadio);
  const cardBackground = (card: typeof flowchartCard) => card.evaluate(async element => {
    await Promise.all(element.getAnimations().map(animation => animation.finished));
    return getComputedStyle(element).backgroundColor;
  });
  await expect(flowchartRadio).toBeEnabled();
  await expect(sequenceRadio).toBeEnabled();
  await expect(flowchartRadio).toBeChecked();
  expect(await cardBackground(flowchartCard)).not.toBe(await cardBackground(sequenceCard));
  await sequenceCard.click();
  await expect(sequenceRadio).toBeChecked();
  expect(await cardBackground(sequenceCard)).not.toBe(await cardBackground(flowchartCard));
  await create.getByRole("button", { name: "Create" }).click();
  await expect(page.getByText("Created Payment decision.")).toBeVisible();
  expect(requests).toHaveLength(1);
  expect(requests[0]).toMatchObject({
    category: "Financial controls",
    displayName: "Payment decision",
    provider: {
      providerKey: "elsa.activity-graph",
      schemaVersion: "2",
      payload: {
        rootActivity: {
          nodeId: "root",
          activityVersionId: "sequence-v1"
        }
      }
    }
  });

  await page.getByRole("tab", { name: "Connections" }).click();
  await expect(page.getByRole("tabpanel", { name: "Connections" }).getByRole("heading", { name: "Completion paths", exact: true })).toBeVisible();
  const source = page.getByRole("combobox", { name: "Designer outcome" });
  const target = page.getByRole("combobox", { name: "Activity outcome" });
  await source.selectOption("completed");
  await target.selectOption("accepted");
  await page.getByRole("button", { name: "Connect", exact: true }).click();
  await source.selectOption("faulted");
  await target.selectOption("accepted");
  await page.getByRole("button", { name: "Connect", exact: true }).click();
  await expect(page.getByText("Completed → Accepted")).toBeVisible();
  await expect(page.getByText("Faulted → Accepted")).toBeVisible();

  await page.getByRole("tab", { name: "Code" }).click();
  const code = page.getByRole("textbox", { name: "Activity Definition JSON" });
  const projection = JSON.parse(await code.inputValue()) as Record<string, unknown>;
  projection.presentationLabel = "Reviewed in JSON";
  await code.fill(JSON.stringify(projection, null, 2));
  await page.getByRole("button", { name: "Apply", exact: true }).click();
  await expect(code).toHaveValue(/Reviewed in JSON/);

  await page.getByRole("button", { name: "Test run" }).click();
  const testRun = page.getByRole("dialog", { name: "Browser graph activity" });
  await expect(testRun).toContainText("Runs draft revision 3 without publishing.");
  await expect(testRun.getByRole("button", { name: "Run test", exact: true })).toBeEnabled();
  expect(requests).toHaveLength(1);
  await testRun.getByRole("button", { name: "Close Test Run" }).click();

  await openMenu(page, "Preview legacy schema");
  await page.getByRole("tab", { name: "Connections" }).click();
  await page.getByText("Compatibility details", { exact: true }).click();
  await expect(page.getByText(/Schema 1 retains its historical single/)).toBeVisible();
  await expect(page.getByRole("button", { name: "Connect", exact: true })).toHaveCount(0);
});

test("Activity Definition input bindings select a public input directly from Literal", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 });
  await mockGraphAuthoring(page);
  await page.goto("/?mode=activity-definition-graph-authoring&theme=dark&bindings=empty&no-javascript=true");

  await page.locator("[data-graph-node-id='write-line-1']").click();
  const syntax = page.getByRole("button", { name: "Message expression syntax: Literal", exact: true });
  await expect(syntax).toBeVisible();
  await chooseFieldAction(page, "Message", "Show activity input bindings");
  const bindings = page.locator(".wf-js-input-bindings");
  await expect(bindings).toBeVisible();
  const picker = bindings.getByLabel("Use input directly");
  await expect(picker).toBeVisible();
  await expect(syntax).toBeVisible();
  await picker.selectOption("customer-id");
  await expect(page.getByRole("button", { name: "Message expression syntax: Request input", exact: true })).toBeVisible();
  await expect(picker).toHaveValue("customer-id");

  await chooseFieldAction(page, "Message", "Hide activity input bindings");
  await expect(bindings).toBeHidden();
  await chooseFieldAction(page, "Message", "Show activity input bindings");
  await expect(bindings).toBeVisible();
  await expect(picker).toHaveValue("customer-id");
  await picker.selectOption("order-id");
  await expect(picker).toHaveValue("order-id");

  await page.setViewportSize({ width: 390, height: 900 });
  await expect(fieldMenu(page, "Message")).toBeVisible();
  await expect(await page.locator(".wf-property-row").evaluate(element => element.scrollWidth === element.clientWidth)).toBe(true);
  await page.screenshot({ path: test.info().outputPath("activity-input-bindings-narrow.png"), fullPage: true });
});

test("Activity Definition empty JavaScript inputs bind directly and restore the selected key after reopening", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 });
  await mockGraphAuthoring(page);
  await page.goto("/?mode=activity-definition-graph-authoring&theme=dark&bindings=empty-javascript");

  const node = page.locator("[data-graph-node-id='write-line-1']");
  await node.click();
  const syntax = page.getByRole("button", { name: "Message expression syntax: JavaScript", exact: true });
  await expect(syntax).toBeVisible();
  await chooseFieldAction(page, "Message", "Show activity input bindings");

  const bindings = page.locator(".wf-js-input-bindings");
  const picker = bindings.getByLabel("Use input directly");
  await expect(bindings.getByLabel("Bind as JavaScript argument")).toBeVisible();
  await picker.selectOption("customer-id");
  await expect(page.getByRole("button", { name: "Message expression syntax: Request input", exact: true })).toBeVisible();
  await expect(picker).toHaveValue("customer-id");

  await page.getByRole("tab", { name: "Code" }).click();
  const code = page.getByRole("textbox", { name: "Activity Definition JSON" });
  const draft = JSON.parse(await code.inputValue()) as {
    implementation: {
      payload: {
        rootActivity: {
          structure: {
            payload: {
              activities: Array<{ inputs?: Array<{ referenceKey: string; value?: unknown }> }>;
            };
          };
        };
      };
    };
  };
  expect(draft.implementation.payload.rootActivity.structure.payload.activities[0]?.inputs?.find(input => input.referenceKey === "message")?.value).toMatchObject({
    expressionType: "WorkflowRequest",
    value: { memberKey: "customer-id" }
  });

  await page.getByRole("tab", { name: "Designer" }).click();
  await page.locator(".react-flow__pane").click({ position: { x: 10, y: 10 } });
  await expect(fieldMenu(page, "Message")).toHaveCount(0);
  await node.click();
  await expect(page.getByRole("button", { name: "Message expression syntax: Request input", exact: true })).toBeVisible();
  await chooseFieldAction(page, "Message", "Show activity input bindings");
  await expect(page.locator(".wf-js-input-bindings").getByLabel("Use input directly")).toHaveValue("customer-id");
});

test("Activity Definition empty JavaScript inputs can bind as an argument before entering the expression", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 });
  await mockGraphAuthoring(page);
  await page.goto("/?mode=activity-definition-graph-authoring&theme=dark&bindings=empty-javascript");

  const node = page.locator("[data-graph-node-id='write-line-1']");
  await node.click();
  await chooseFieldAction(page, "Message", "Show activity input bindings");

  const bindings = page.locator(".wf-js-input-bindings");
  const argumentPicker = bindings.getByLabel("Bind as JavaScript argument");
  await expect(bindings.getByLabel("Use input directly")).toBeVisible();
  await argumentPicker.selectOption("CustomerId");
  await expect(page.getByRole("button", { name: "Message expression syntax: JavaScript", exact: true })).toBeVisible();
  await page.getByRole("button", { name: "JavaScript expression. Activate to edit.", exact: true }).click();
  const source = page.locator(".cm-content[contenteditable='true']");
  await expect(source).toBeVisible();
  await expect(source).toHaveText("");
  await source.fill("args.CustomerId");

  await page.getByRole("tab", { name: "Code" }).click();
  const code = page.getByRole("textbox", { name: "Activity Definition JSON" });
  const draft = JSON.parse(await code.inputValue()) as {
    implementation: {
      payload: {
        rootActivity: {
          structure: {
            payload: {
              activities: Array<{ inputs?: Array<{ referenceKey: string; value?: unknown }> }>;
            };
          };
        };
      };
    };
  };
  expect(draft.implementation.payload.rootActivity.structure.payload.activities[0]?.inputs?.find(input => input.referenceKey === "message")?.value).toMatchObject({
    expressionType: "JavaScript",
    value: {
      language: "JavaScript",
      source: "args.CustomerId",
      parameters: { CustomerId: { kind: "WorkflowRequest", memberKey: "customer-id" } }
    }
  });

  await page.getByRole("tab", { name: "Designer" }).click();
  await page.locator(".react-flow__pane").click({ position: { x: 10, y: 10 } });
  await node.click();
  await page.getByRole("button", { name: "JavaScript expression. Activate to edit.", exact: true }).click();
  const reopenedSource = page.locator(".cm-content[contenteditable='true']");
  await expect(reopenedSource).toHaveText("args.CustomerId");
  await chooseFieldAction(page, "Message", "Show activity input bindings");
  await expect(page.locator(".wf-js-input-binding-list")).toContainText("CustomerId → args.CustomerId");
});

test("Activity Definition input bindings open from the field menu, and Escape leads back to it", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 });
  await mockGraphAuthoring(page);
  await page.goto("/?mode=activity-definition-graph-authoring&theme=dark&bindings=true");

  await page.locator("[data-graph-node-id='write-line-1']").click();
  const bindings = page.locator(".wf-js-input-bindings");
  await expect(bindings).toBeHidden();

  await chooseFieldAction(page, "Message", "Show activity input bindings");
  await expect(bindings).toBeVisible();
  await expect(bindings.locator(".wf-js-input-binding-list")).toContainText("CustomerId → args.customer");
  await bindings.getByLabel("Bind as JavaScript argument").focus();
  await page.keyboard.press("Escape");
  await expect(bindings).toBeHidden();
  await expect(fieldMenu(page, "Message")).toBeFocused();
});

async function openMenu(page: Page, item: string) {
  await page.getByRole("button", { name: "More activity actions", exact: true }).click();
  await page.getByRole("menuitem", { name: item, exact: true }).click();
}
