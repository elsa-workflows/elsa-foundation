import { expect, type Page, test } from "@playwright/test";
import { checkStudioPage } from "../../ui/src/testing/checkStudioPage.mjs";

async function openSampleModule(page: Page) {
  await page.route("**/samples/weather-forecast", route => route.fulfill({ json: [{ date: "2026-10-31", summary: "Sunny", temperatureC: 20, temperatureF: 68 }] }));
  await page.goto("/module-ui.html");
  await expect(page.getByRole("cell", { name: "Sunny", exact: true })).toBeVisible();
}

test("the sample module passes the page check", async ({ page }) => {
  await openSampleModule(page);
  const root = page.locator("html");
  const mode = await root.getAttribute("data-theme-mode");
  const size = page.viewportSize();
  await checkStudioPage(page);
  expect(await root.getAttribute("data-theme-mode")).toBe(mode);
  expect(page.viewportSize()).toEqual(size);
});

test("a check that fails leaves the page as it was", async ({ page }) => {
  await openSampleModule(page);
  const mode = await page.locator("html").getAttribute("data-theme-mode");
  const size = page.viewportSize();
  await page.evaluate(() => Object.defineProperty(window, "axe", { get: () => ({ run: () => Promise.reject(new Error("Axe failed")) }), set() {} }));
  await expect(checkStudioPage(page)).rejects.toThrow("Axe failed");
  expect(await page.locator("html").getAttribute("data-theme-mode")).toBe(mode);
  expect(page.viewportSize()).toEqual(size);
});

test("a forecast opens from the list, saves and passes the page check", async ({ page }) => {
  const forecast = { date: "2026-10-31", summary: "Sunny", temperatureC: 20, temperatureF: 68 };
  await openSampleModule(page);
  await page.route("**/samples/weather-forecast/2026-10-31", async route => {
    if (route.request().method() === "PUT") forecast.summary = route.request().postDataJSON().summary;
    await route.fulfill({ json: forecast });
  });
  await page.getByRole("row", { name: /Sunny/ }).press("Enter");
  const summary = page.getByLabel("Summary");
  await summary.fill("Windy");
  await checkStudioPage(page);
  await page.getByRole("button", { name: "Discard" }).click();
  await expect(summary).toHaveValue("Sunny");
  await page.route("**/samples/weather-forecast/2026-10-31", route => route.fulfill({ status: 500 }), { times: 1 });
  await summary.fill("Windy");
  await summary.press("Enter");
  await expect(page.getByRole("alert")).toContainText("could not be saved");
  await summary.fill("Sunny");
  await expect(page.getByRole("alert")).toHaveCount(0);
  await summary.fill("Windy");
  await summary.press("Enter");
  await expect(page.getByText("You have unsaved changes.")).toHaveCount(0);
  await expect(summary).toHaveValue("Windy");
  expect(forecast.summary).toBe("Windy");
});

test("the page check names the mode, the width and the element of each problem", async ({ page }) => {
  await openSampleModule(page);
  await page.addStyleTag({ content: `
    html[data-theme-mode="light"] #faint { color: #eee; background: #fff; }
    @media (max-width: 400px) { #wide { width: 600px; } }` });
  await page.locator(".studio-page").first().evaluate(element => element.insertAdjacentHTML("beforeend", '<p id="faint">Faint</p><div id="wide">Wide</div>'));
  const message = await checkStudioPage(page).then(() => "", error => String(error));
  expect(message).toMatch(/light, 1440 px: .*contrast.*#faint/);
  expect(message).toMatch(/dark, 390 px: the page scrolls sideways by \d+ px/);
  expect(message).not.toMatch(/dark, \d+ px: .*contrast/);
  expect(message).not.toMatch(/1440 px: the page scrolls/);
});

test("the secrets list passes the page check", async ({ page }) => {
  await page.goto("/secret-scopes.html?scenario=inventory");
  await expect(page.getByRole("table").getByRole("cell").first()).toBeVisible();
  await checkStudioPage(page);
});
