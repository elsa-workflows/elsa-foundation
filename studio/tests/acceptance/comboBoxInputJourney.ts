import { expect, type Page, type TestInfo } from "@playwright/test";
import type { Capture } from "./activityDataJourneySupport";
import { studioBackendLink } from "./studioBackendLink";
import { openInspector, saveWorkflow } from "../workflowEditor";

/** An author picks a common content type or status code or types another one and writes a body of several lines, and all of it survives reopening the workflow. */
export async function comboBoxInputJourney(page: Page, info: TestInfo, capture: Capture, registerDefinition: (id: string) => void) {
  const backend = process.env.ELSA_WORKBENCH_URL!;
  async function api<T>(path: string, data?: unknown): Promise<T> {
    const response = await page.request.fetch(backend + path, data === undefined ? {} : { method: "POST", data });
    expect(response.ok(), `${path}: ${response.status()} ${await response.text()}`).toBe(true);
    return await response.json() as T;
  }
  async function activity(nodeId: string, type: string) {
    const catalog = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(
      `/design/activities/definitions?search=${encodeURIComponent(type)}`);
    const definition = catalog.items.find(item => item.definition.activityTypeKey === type)?.definition;
    expect(definition, type).toBeDefined();
    return { nodeId, activityVersionId: definition!.headVersionId, inputs: [], outputs: [] };
  }
  const activities = [await activity("request", "Elsa.SendHttpRequest"), await activity("answer", "Elsa.WriteHttpResponse")];
  const { definition } = await api<{ definition: { id: string } }>("/design/workflows/definitions", {
    name: `Content types ${info.project.name}`, operationKey: crypto.randomUUID(), initialState: {
      rootActivity: { ...await activity("root", "Elsa.Sequence"),
        structure: { kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { activities } } },
      variables: [], inputs: [], outputs: []
    }
  });
  registerDefinition(definition.id);

  const field = page.getByRole("combobox", { name: "Content type", exact: false });
  const list = page.getByRole("listbox", { name: /^Content type suggestions$/i });
  async function openActivity(nodeId: string) {
    await page.goto(studioBackendLink(page, `/workflows/definitions?definition=${encodeURIComponent(definition.id)}`));
    await page.locator(`.wf-sequence-step[data-id="${nodeId}"]`).click();
    await openInspector(page);
  }

  await openActivity("answer");
  await field.click();
  await expect(list.getByRole("option", { name: "text/html", exact: true })).toBeVisible();
  await capture(page, info, "content-type-list");
  // Escape closes the list only: on a phone the inspector is a sheet that would close too.
  await field.press("Escape");
  await expect(list).toHaveCount(0);
  await expect(field).toBeFocused();
  await field.click();
  await list.getByRole("option", { name: "text/html", exact: true }).click();
  await saveWorkflow(page);
  await openActivity("answer");
  await expect(field).toHaveValue("text/html");

  await field.fill("application/vnd.acme+json");
  await expect(list).toHaveCount(0);
  await saveWorkflow(page);
  await openActivity("answer");
  await expect(field).toHaveValue("application/vnd.acme+json");
  await capture(page, info, "content-type-other-value");

  const status = page.getByRole("combobox", { name: "Status code", exact: false });
  const codes = page.getByRole("listbox", { name: /^Status code suggestions$/i });
  const body = page.getByRole("textbox", { name: "Body", exact: true });
  await expect(status).toHaveValue("200");
  await status.click();
  await capture(page, info, "status-code-list");
  await codes.getByRole("option", { name: "404 Not Found", exact: true }).click();
  await expect(status).toHaveValue("404");
  await status.fill("teapot");
  await expect(page.getByText("Enter a valid whole number.", { exact: true })).toBeVisible();
  await status.fill("418");
  await body.fill("I'm a teapot.\nShort and stout.");
  await saveWorkflow(page);
  await openActivity("answer");
  await expect(status).toHaveValue("418");
  await expect(body).toHaveValue("I'm a teapot.\nShort and stout.");
  await capture(page, info, "status-code-and-body");

  await openActivity("request");
  await page.getByText("More options", { exact: true }).click();
  await field.click();
  await expect(list.getByRole("option", { name: "application/xml", exact: true })).toBeVisible();
  await capture(page, info, "request-content-type-list");
  await field.press("Escape");

  const fails = page.getByRole("switch", { name: "Fail when the request fails", exact: true });
  await expect(fails).not.toBeChecked();
  await fails.check();
  await saveWorkflow(page);
  await openActivity("request");
  await expect(fails).toBeChecked();
  await fails.scrollIntoViewIfNeeded();
  await capture(page, info, "request-fails-setting");

  // A list too long to show in full scrolls to the value that Arrow up selects.
  await page.goto(studioBackendLink(page, "/workflows/activity-definitions"));
  await page.getByRole("button", { name: "New activity definition", exact: true }).first().click();
  const category = page.getByRole("dialog", { name: "New activity definition", exact: true }).getByRole("combobox", { name: "Category", exact: true });
  await category.hover(); // Waits until the dialog has finished sliding in.
  await category.focus();
  await category.press("ArrowUp");
  await expect(page.getByRole("listbox", { name: "Category suggestions" }).getByRole("option", { selected: true })).toBeInViewport({ ratio: 0.9 });
  await capture(page, info, "category-last-value");
}
