import { expect, test } from "@playwright/test";
import { issueList, issuesToggle } from "../workflowEditor";

test("validation and rejection copy names activities by display name, not node id", async ({ page }) => {
  await page.setViewportSize({ width: 960, height: 720 });
  await page.goto("/?mode=validation-labels&theme=light");

  const fixture = page.getByTestId("validation-labels-fixture");
  await expect(fixture).toBeVisible();
  await issuesToggle(page).click();
  await expect(fixture).toContainText("Required input \"Text\" on \"Say hello\" (Write Line) is empty.");
  await expect(fixture).not.toContainText("writeline-22ab948a");
  await expect(fixture).not.toContainText("pinned default");
  await expect(page.locator(".wf-alert-code")).toHaveText("VF-ACT-003");
  await expect(page.locator(".wf-runtime-reason")).toHaveAttribute("title", /writeline-22ab948a/);
});

test("wraps long warnings in the list of issues on a narrow screen", async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 720 });
  await page.goto("/?mode=validation-labels&warnings=1");

  await expect(issuesToggle(page)).toHaveText("2 warnings");
  await issuesToggle(page).click();
  const warnings = issueList(page).getByRole("button");
  await expect(warnings).toHaveCount(2);
  await expect(warnings.first()).toContainText("If this is demo-only logging, no action is needed.");
  expect(await warnings.evaluateAll(items => items.every(item => item.scrollWidth <= item.clientWidth))).toBe(true);
});

for (const theme of ["light", "dark"]) {
  test(`compilation rejection retains its reason without execution requests or controls (${theme})`, async ({ page }) => {
    const requests: string[] = [];
    await page.route("**/rejected-fixture-api/**", async route => {
      requests.push(route.request().url());
      await route.fulfill({ status: 404, contentType: "application/json", body: JSON.stringify({ message: "Workflow test run was not found." }) });
    });
    await page.clock.install();
    await page.goto(`/?mode=validation-labels&theme=${theme}`);
    const summary = page.getByRole("region", { name: "Test run summary", exact: true });
    await expect(summary.locator(".wf-runtime-status-outcome")).toBeVisible();
    await expect(summary.locator(".studio-status-chip")).toHaveText("Rejected");
    await expect(page.locator(".wf-runtime-reason")).toContainText("Say hello");
    await expect(page.getByRole("region", { name: "Test Run controls" })).toHaveCount(0);
    await expect(page.getByRole("button", { name: "Reconnect execution" })).toHaveCount(0);
    await page.clock.runFor(10000);
    await expect(page.getByTestId("validation-labels-fixture")).not.toContainText("Workflow test run was not found.");
    expect(requests).toEqual([]);
  });
}
