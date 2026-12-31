import { expect, type Page, type TestInfo } from "@playwright/test";
import type { Capture } from "./activityDataJourneySupport";
import { studioBackendLink } from "./studioBackendLink";
import { expectSaved, reviewPublication } from "../workflowEditor";

/**
 * A newcomer starts from the built-in examples, as a flowchart and as a sequence, and sees each of them run. An
 * administrator who doesn't need the examples hides them for everyone. Deleting a published example ends its route.
 */
export async function builtInTemplatesJourney(page: Page, info: TestInfo, capture: Capture, registerCleanup: (cleanup: () => Promise<void>) => void) {
  const base = process.env.ELSA_WORKBENCH_URL!;
  const viewport = page.viewportSize()!;
  const desktop = { width: 1440, height: 1000 };
  const dialog = page.getByRole("dialog", { name: "New workflow", exact: true });
  const startingPoint = dialog.getByRole("combobox", { name: "Starting point", exact: true });
  const offered = () => startingPoint.locator("option").allTextContents();
  const openDialog = async () => {
    await page.goto(studioBackendLink(page, "/workflows/definitions"));
    await page.getByRole("button", { name: "New workflow", exact: true }).first().click();
    await expect(startingPoint).toHaveAttribute("aria-busy", "false");
  };
  const create = async () => {
    const creating = page.waitForResponse(response => response.request().method() === "POST" && new URL(response.url()).pathname.endsWith("/design/workflows/definitions"));
    await dialog.getByRole("button", { name: "Create", exact: true }).click();
    const { definition } = await (await creating).json() as { definition: { id: string } };
    registerCleanup(async () => { expect((await page.request.delete(`${base}/design/workflows/definitions/${definition.id}`)).ok()).toBe(true); });
    await expect(page.getByRole("button", { name: "More workflow actions", exact: true })).toBeVisible({ timeout: 30_000 });
  };

  await openDialog();
  await startingPoint.selectOption({ label: "Hello world" });
  await expect(dialog.getByRole("radio", { name: "Flowchart", exact: true })).toBeChecked();
  await capture(page, info, "starting-point-hello-world");
  await create();
  const steps = page.locator(".react-flow__node");
  await expect(steps).toHaveCount(2);
  await capture(page, info, "hello-world-flowchart");
  // The gap has to show the connection, whatever the zoom is.
  const [first, second] = await Promise.all([steps.nth(0).boundingBox(), steps.nth(1).boundingBox()]);
  expect(second!.x - first!.x - first!.width).toBeGreaterThan(first!.width / 2);

  await page.setViewportSize(desktop);
  await page.getByRole("button", { name: "Test run", exact: true }).click();
  await page.getByRole("button", { name: "Start Test Run", exact: true }).click();
  await expect(page.getByRole("region", { name: "Test run summary", exact: true })).toContainText("Completed", { timeout: 30_000 });
  await capture(page, info, "hello-world-test-run");

  await openDialog();
  await startingPoint.selectOption({ label: "HTTP request and response" });
  await dialog.getByRole("radio", { name: "Sequence", exact: true }).press("Space");
  await page.setViewportSize(viewport);
  await capture(page, info, "starting-point-http-sequence");
  // A route starts one workflow, and the other projects of this run publish the same example.
  const route = `hello-${info.project.name}-${Date.now()}`;
  await dialog.getByRole("textbox", { name: "Display name", exact: true }).fill(route);
  await create();
  await expect(page.locator(".wf-sequence-step")).toHaveCount(2);
  await capture(page, info, "http-sequence");
  await page.setViewportSize(desktop);
  await page.locator(".wf-sequence-step").first().click();
  const path = page.getByRole("textbox", { name: "Path", exact: true });
  await path.fill(`/${route}`);
  await path.press("Tab");
  await expectSaved(page);
  await reviewPublication(page);
  await page.getByRole("dialog", { name: "Publish workflow", exact: true }).getByRole("button", { name: "Publish", exact: true }).click({ timeout: 60_000 });
  const published = page.getByRole("dialog", { name: "Published", exact: true });
  await expect(published).toBeVisible({ timeout: 60_000 });
  await published.getByRole("button", { name: "Close", exact: true }).click();
  const reply = await page.request.post(`${base}/workflows/http/${route}`);
  expect(reply.status(), await reply.text()).toBe(200);
  expect(await reply.json()).toEqual({ message: "Hello from Elsa" });
  await page.setViewportSize(viewport);

  await page.goto(studioBackendLink(page, `/workflows/definitions?search=${route}`));
  await page.getByRole("button", { name: `Actions for ${route}`, exact: true }).click();
  await page.getByRole("menuitem", { name: "Delete", exact: true }).click();
  await expect(page.getByText("This workflow is published.")).toBeVisible();
  await capture(page, info, "delete-published-workflow");
  await page.getByRole("button", { name: "Delete", exact: true }).click();
  await expect(page.getByRole("button", { name: `Actions for ${route}`, exact: true })).toHaveCount(0);
  expect((await page.request.post(`${base}/workflows/http/${route}`)).status()).toBe(404);

  const openTemplates = async () => {
    await page.goto(studioBackendLink(page, "/workflows/templates"));
    await page.getByRole("tab", { name: "Built-in" }).click();
  };
  const chooseForAll = async (name: string) => {
    await page.getByRole("button", { name: "Manage", exact: true }).click();
    await page.getByRole("menuitem", { name, exact: true }).click();
  };
  const row = (name: string) => page.getByRole("row").filter({ hasText: name });
  await openTemplates();
  registerCleanup(async () => {
    await openTemplates();
    await page.getByRole("button", { name: "Manage", exact: true }).click();
    const showAll = page.getByRole("menuitem", { name: "Show all for everyone", exact: true });
    if (await showAll.isEnabled()) await showAll.click();
  });
  await page.getByRole("button", { name: "Actions for HTTP request and response", exact: true }).click();
  await page.getByRole("menuitem", { name: "Hide for everyone", exact: true }).click();
  await expect(row("HTTP request and response")).toContainText("Hidden");
  await expect(row("Hello world")).toContainText("Ready");
  await capture(page, info, "templates-one-hidden");
  await openDialog();
  expect(await offered()).toContain("Hello world");
  expect(await offered()).not.toContain("HTTP request and response");
  await openTemplates();
  await chooseForAll("Hide all for everyone");
  await expect(row("Hello world")).toContainText("Hidden");
  await openDialog();
  expect((await offered()).filter(name => ["Blank workflow", "Hello world", "HTTP request and response"].includes(name))).toEqual(["Blank workflow"]);
  await capture(page, info, "starting-point-all-hidden");
  await openTemplates();
  await chooseForAll("Show all for everyone");
  await expect(row("Hello world")).toContainText("Ready");
}
