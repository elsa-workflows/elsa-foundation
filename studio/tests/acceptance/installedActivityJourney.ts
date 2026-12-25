import { expect, type Page, type TestInfo } from "@playwright/test";
import { activityDataSupport, attachActivityDataJson, type Capture } from "./activityDataJourneySupport";
import { studioBackendLink } from "./studioBackendLink";

const waitingKey = "Fixture.WaitForApproval";
const observeKey = "Fixture.ObserveText";
const reason = "This host cannot run the approval wait. Use a user task instead.";
type CatalogEntry = { activityTypeKey: string; displayName: string; available: boolean; availabilityReason: string | null };

/**
 * An installed .NET activity the kernel host does not run yet (the fixture's Wait For Approval, which waits) is left out
 * of the toolbox, and the catalog and the availability page say why. An installed activity it runs stays in the toolbox.
 */
export async function hiddenInstalledActivityJourney(page: Page, info: TestInfo, capture: Capture, registerCleanup: (cleanup: () => Promise<void>) => void) {
  const s = await activityDataSupport(page, info, registerCleanup);
  const all = await s.api<{ activities: CatalogEntry[] }>("/design/activities/catalog?availability=All");
  const waiting = all.activities.find(item => item.activityTypeKey === waitingKey);
  expect(waiting, "The waiting fixture activity is installed").toBeTruthy();
  expect(waiting).toMatchObject({ available: false, availabilityReason: reason });
  const addable = await s.api<{ activities: CatalogEntry[] }>("/design/activities/catalog");
  expect(addable.activities.map(item => item.activityTypeKey), "The toolbox catalog leaves the waiting activity out").not.toContain(waitingKey);
  expect(addable.activities.map(item => item.activityTypeKey), "An installed activity the host runs stays in the toolbox").toContain(observeKey);
  await attachActivityDataJson(info, "installed-activity-catalog.json", { waiting, addableObserveText: true, addableWaiting: false });

  const created = await s.seed("hidden installed activity", s.root([s.line()]));
  await s.open(created);
  if (page.viewportSize()!.width <= 600) {
    await s.canvas();
    const expand = page.getByRole("button", { name: "Expand activities panel", exact: true });
    if (await expand.isVisible()) await expand.click();
  }
  const search = page.getByRole("searchbox", { name: "Search activity palette", exact: true });
  await search.fill("Observe");
  await expect(page.getByText("Observe Text", { exact: true }).first()).toBeVisible();
  await search.fill("Approval");
  await expect(page.getByText(waiting!.displayName, { exact: true })).toHaveCount(0);
  await capture(page, info, "installed-hidden-toolbox");

  await page.goto(studioBackendLink(page, "/settings/workflows-activity-availability"));
  await page.getByRole("searchbox", { name: "Search activities", exact: true }).fill(waiting!.displayName);
  const row = page.locator(".activity-availability-row").filter({ hasText: waiting!.displayName });
  await expect(row).toHaveCount(1);
  await expect(row.getByRole("checkbox", { name: waiting!.displayName, exact: true })).toBeDisabled();
  await expect(row).toContainText("Blocked by the server");
  await expect(row).toContainText(reason);
  const overflow = await page.evaluate(() => [document.documentElement, document.body, ...document.querySelectorAll(".content, .settings-pane, .studio-detail-page")]
    .map(element => element.scrollWidth - element.clientWidth));
  expect(Math.max(...overflow), "No horizontal overflow on the Activity availability page").toBeLessThanOrEqual(0);
  await row.scrollIntoViewIfNeeded();
  await capture(page, info, "installed-hidden-availability");

  await row.getByRole("button", { name: `Details of ${waiting!.displayName}`, exact: true }).click();
  await expect(row.getByRole("definition").filter({ hasText: waitingKey })).toBeVisible();
  await row.scrollIntoViewIfNeeded();
  await capture(page, info, "installed-hidden-details");
}
