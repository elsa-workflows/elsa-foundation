import { expect, type Page, type TestInfo } from "@playwright/test";
import { activityDataSupport, attachActivityDataJson, type Capture } from "./activityDataJourneySupport";
import { studioBackendLink } from "./studioBackendLink";

const waitingKey = "Elsa.Workbench.ActivityDataSelectionProof.WaitForApproval";
const observeKey = "Elsa.Workbench.ActivityDataSelectionProof.ObserveText";
const reason = "This activity waits before it finishes, which this host does not run for installed activities yet.";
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
  await expect(page.getByText("Loading availability…", { exact: true })).toHaveCount(0, { timeout: 30_000 });
  await page.getByLabel("Filter activities", { exact: true }).fill(waiting!.displayName);
  const row = page.locator(".availability-activity-row").filter({ hasText: waiting!.displayName });
  await expect(row).toHaveCount(1);
  await expect(row.locator(".availability-activity-description")).toHaveText(reason);
  await expect(row.locator(".availability-state")).toHaveText("Host blocked");
  await expect(page.getByRole("switch", { name: "Activities in the kernel-installed-waits set available in new workflows", exact: true })).toBeVisible();
  // At every width the row shows its name and reason whole, and the page does not scroll sideways (#6407).
  for (const part of [row.locator(".availability-activity-title-line strong"), row.locator(".availability-activity-description")]) {
    const clipped = await part.evaluate(element => ({ x: element.scrollWidth - element.clientWidth, y: element.scrollHeight - element.clientHeight }));
    expect(clipped, "The row's name and reason are not clipped or cut short").toEqual({ x: 0, y: 0 });
  }
  const list = (await page.locator(".availability-activity-list").boundingBox())!;
  const toggle = (await row.getByRole("switch").boundingBox())!;
  expect(toggle.x + toggle.width, "The row's switch stays inside the list").toBeLessThanOrEqual(list.x + list.width);
  const overflow = await page.evaluate(() => [document.documentElement, document.body, ...document.querySelectorAll(".content, .settings-pane, .availability-body, .availability-activity-list")]
    .map(element => element.scrollWidth - element.clientWidth));
  expect(Math.max(...overflow), "No horizontal overflow on the Activity availability page").toBeLessThanOrEqual(0);
  await row.scrollIntoViewIfNeeded();
  await capture(page, info, "installed-hidden-availability");

  // The row's details give the whole reason at any width.
  await row.locator(".availability-activity-open").click();
  const details = page.getByRole("complementary", { name: `${waiting!.displayName} details`, exact: true });
  await expect(details).toBeVisible();
  await expect(details.locator(".availability-details-status")).toContainText("Host blocked");
  await expect(details.locator(".availability-details-status")).toContainText(reason);
  await details.scrollIntoViewIfNeeded();
  await capture(page, info, "installed-hidden-details");
}
