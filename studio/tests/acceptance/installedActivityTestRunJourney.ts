import { expect, type Page, type Request, type TestInfo } from "@playwright/test";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;

const startRoute = /\/publishing\/activity-versions\/([^/]+)\/test-runs$/;

/** An installed .NET activity runs on its own, or Studio says why this one cannot. */
export async function installedActivityTestRunJourney(page: Page, info: TestInfo, capture: Capture) {
  page.setDefaultTimeout(18_000);
  const started: string[] = [];
  page.on("request", (request: Request) => {
    const match = startRoute.exec(new URL(request.url()).pathname);
    if (match && request.method() === "POST") started.push(decodeURIComponent(match[1]));
  });

  const inline = await runInstalled("Inline");
  await expect(inline.getByRole("status", { name: "Result status", exact: true })).toContainText("Available");
  await expect(inline.getByText("Done", { exact: true })).toBeVisible();
  await capture(page, info, "installed-run-result");
  await inline.getByText("Run details", { exact: true }).press("Enter");
  await expect(inline.getByRole("link", { name: "Open Outer activity execution", exact: true })).toBeVisible();

  const readLine = await runInstalled("Read Line");
  await expect(readLine.getByRole("alert")).toContainText("Elsa.ReadLine cannot run on its own.");
  await capture(page, info, "installed-run-refused");
  await readLine.getByText("Run details", { exact: true }).press("Enter");
  await expect(readLine.getByRole("link", { name: "Open Outer activity execution", exact: true })).toHaveCount(0);

  async function runInstalled(name: string) {
    await page.goto("/workflows/activity-definitions");
    await page.getByRole("button", { name: "Built-in", exact: true }).click();
    await page.getByRole("searchbox", { name: "Search", exact: true }).fill(name);
    await page.getByRole("row", { name: `Open Activity Definition ${name}`, exact: true }).press("Enter");
    await expect.poll(() => new URL(page.url()).searchParams.get("version")).toBeTruthy();
    const versionId = new URL(page.url()).searchParams.get("version");
    await page.getByRole("button", { name: "Test run", exact: true }).press("Enter");
    const dialog = page.getByRole("dialog", { name: `Test run: ${name}` });
    started.length = 0;
    await dialog.getByRole("button", { name: "Run test", exact: true }).press("Enter");
    const result = dialog.getByRole("region", { name: "Test run result", exact: true });
    await expect(result.getByRole("status", { name: "Result status", exact: true })).toContainText(/Available|Failed/);
    expect(started, "Studio tests exactly the version on screen, once").toEqual([versionId]);
    return result;
  }
}
