import { expect, test, type Page } from "@playwright/test";

const breadcrumbs = (page: Page) => page.getByRole("navigation", { name: "Breadcrumb", exact: true });
const heading = (page: Page, name: string) => page.getByRole("heading", { name, exact: true });
const openAuthoring = (page: Page) => page.getByRole("row", { name: /^Authoring ·/ }).click();
const answerDiscard = (page: Page, answer: string) => page.getByRole("dialog", { name: "Discard unsaved changes?" }).getByRole("button", { name: answer }).click();

test.beforeEach(async ({ page }) => {
  await page.route("**/authoring/capabilities", route => route.fulfill({ json: { capabilities: [{ id: "elsa.api.workflow-design", contractVersion: "1", links: [] }] } }));
  await page.route("**/runtime/capabilities", route => route.fulfill({ json: { capabilities: [{ id: "elsa.api.runtime", contractVersion: "1", links: [] }] } }));
  await page.goto("/backendConnections.html");
  await expect(heading(page, "Backends")).toBeVisible();
});

test("creates, renames and deletes a personal backend that survives a reload", async ({ page }) => {
  await page.getByRole("button", { name: "New backend", exact: true }).click();
  const dialog = page.getByRole("dialog", { name: "New backend" });
  await expect(dialog.getByLabel("Name (required)")).toBeFocused();
  await dialog.getByLabel("Address (required)").fill("personal.example");
  await dialog.getByRole("button", { name: "Create", exact: true }).click();
  await expect(dialog.getByText("Enter a name.", { exact: true })).toBeVisible();
  await expect(dialog.getByText("Enter an address that starts with http:// or https://.", { exact: true })).toBeVisible();
  await dialog.getByLabel("Name (required)").fill("My personal backend");
  await dialog.getByLabel("Address (required)").fill("https://personal.example/shell/");
  await dialog.getByRole("button", { name: "Create", exact: true }).click();
  await expect(dialog).toHaveCount(0);
  await page.getByRole("row", { name: /^My personal backend/ }).click();

  await expect(heading(page, "My personal backend")).toBeVisible();
  const name = page.getByLabel("Name (required)");
  const backendsLink = breadcrumbs(page).getByRole("link", { name: "Backends", exact: true });
  await name.fill("Unsaved backend name");
  await backendsLink.click();
  await answerDiscard(page, "Keep editing");
  await expect(name).toHaveValue("Unsaved backend name");
  await backendsLink.click();
  await answerDiscard(page, "Discard changes");
  await expect(heading(page, "Backends")).toBeVisible();

  await page.getByRole("row", { name: /^My personal backend/ }).click();
  await name.fill("Renamed backend");
  await page.getByRole("button", { name: "Save", exact: true }).click();
  await expect(heading(page, "Renamed backend")).toBeVisible();
  await page.reload();
  await page.getByRole("row", { name: /^Renamed backend/ }).click();
  await page.getByRole("button", { name: "Delete", exact: true }).click();
  await page.getByRole("dialog", { name: "Delete backend?" }).getByRole("button", { name: "Delete", exact: true }).click();
  await expect(heading(page, "Backends")).toBeVisible();
  await expect(page.getByRole("row", { name: /^Renamed backend/ })).toHaveCount(0);
});

test("refreshing the list shows a backend that another browser tab added", async ({ page }) => {
  await page.evaluate(() => {
    const identity = JSON.stringify([window.location.origin, "default", "anonymous", "default"]);
    localStorage.setItem(`elsa.studio.backend-profiles.v1:${identity}`, JSON.stringify({
      revision: "other-tab", profiles: [{ id: "personal-other", name: "From another tab", baseUrl: "https://other.example/", environment: "Test" }]
    }));
  });
  await page.getByRole("button", { name: "Refresh backends", exact: true }).click();
  await expect(page.getByRole("row", { name: /^From another tab/ })).toBeVisible();
});

test("a change keeps what another browser tab changed meanwhile", async ({ page }) => {
  const create = async (tab: Page, name: string) => {
    await tab.getByRole("button", { name: "New backend", exact: true }).click();
    const dialog = tab.getByRole("dialog", { name: "New backend" });
    await dialog.getByLabel("Name (required)").fill(name);
    await dialog.getByLabel("Address (required)").fill("https://personal.example/");
    await dialog.getByRole("button", { name: "Create", exact: true }).click();
    await expect(dialog).toHaveCount(0);
  };
  const other = await page.context().newPage();
  await other.goto("/backendConnections.html");
  await create(other, "From another tab");
  await create(page, "From this tab");
  await expect(page.getByRole("row", { name: /^From another tab/ })).toBeVisible();
  await expect(page.getByRole("row", { name: /^From this tab/ })).toBeVisible();
});

test("an address that is not an Elsa server is named as such, once", async ({ page }) => {
  await page.getByRole("row", { name: /^Runtime / }).click();
  await page.route("**/runtime/capabilities", route => route.fulfill({ contentType: "text/html", body: "<!doctype html><title>Shop</title>" }));
  await page.getByRole("button", { name: "Test connection", exact: true }).click();
  await expect(page.getByRole("alert")).toHaveText("The connection test failed. There is no Elsa server at this address.");
  await expect(page.getByRole("button", { name: "Test connection", exact: true })).toBeFocused();
  await page.getByRole("button", { name: "Connect", exact: true }).click();
  await expect(page.getByText("There is no Elsa server at this address.")).toHaveCount(1);
});

test("a backend that no longer exists leads back to the list", async ({ page }) => {
  await page.goto("/backendConnections.html?path=%2Fsettings%2Fbackends%2Fmissing-profile");
  await expect(heading(page, "The backend could not be loaded")).toBeVisible();
  await breadcrumbs(page).getByRole("link", { name: "Backends", exact: true }).click();
  await expect(heading(page, "Backends")).toBeVisible();
});

test("without a connection, any address shows the list", async ({ page }) => {
  await page.goto("/backendConnections.html?path=%2Fworkflows%2Fdefinitions%2Forder-intake");
  await expect(page.getByRole("row", { name: /^Authoring ·/ })).toBeVisible();
});

test("a configured backend is read-only and another one can be connected", async ({ page }) => {
  await openAuthoring(page);
  await expect(page.getByText("This backend is set in the configuration of your Studio host.", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: /^(Save|Delete)$/ })).toHaveCount(0);
  await expect(page.getByRole("cell", { name: "elsa.api.workflow-design" })).toBeVisible();
  await page.getByRole("button", { name: /Select backend/ }).click();
  await page.getByRole("button", { name: /Runtime.*Connect/ }).click();
  await expect(page.locator("html")).toHaveAttribute("data-committed-backend-url", "/?backend=runtime");
});

for (const mode of ["light", "dark"] as const) for (const width of [320, 390, 768, 1440]) test(`long backend names fit at ${width}px in ${mode}`, async ({ page }) => {
  await page.emulateMedia({ colorScheme: mode });
  await page.setViewportSize({ width, height: 900 });
  const fits = () => expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
  await fits();
  await openAuthoring(page);
  await fits();
});

test("a failed test of the connected backend removes its capabilities", async ({ page }) => {
  await openAuthoring(page);
  await expect(page.getByRole("cell", { name: "elsa.api.workflow-design" })).toBeVisible();
  await page.route("**/authoring/capabilities", route => route.fulfill({ status: 403, json: { message: "Access denied" } }));
  await page.getByRole("button", { name: "Test connection", exact: true }).click();
  await expect(page.getByRole("alert")).toContainText("The connection test failed.");
  await expect(page.getByRole("cell", { name: "elsa.api.workflow-design" })).toHaveCount(0);
  await expect(page.getByText("Unavailable", { exact: true })).toBeVisible();
});
