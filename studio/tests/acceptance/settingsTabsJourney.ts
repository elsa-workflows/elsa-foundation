import { expect, type Locator, type Page, type TestInfo } from "@playwright/test";
import axe from "axe-core";

async function assertLinkedTabs(scope: Locator) {
  const errors = await scope.evaluate(element => {
    const problems: string[] = [];
    const ids = Array.from(element.querySelectorAll("[id]"), node => node.id);
    if (new Set(ids).size !== ids.length) problems.push("Duplicate IDs");
    const tabs = element.querySelectorAll('[role="tab"]');
    if (!tabs.length) problems.push("No tabs rendered");
    for (const tab of tabs) {
      const panel = document.getElementById(tab.getAttribute("aria-controls") ?? "");
      const selected = tab.getAttribute("aria-selected") === "true";
      if (!panel || panel.getAttribute("role") !== "tabpanel" || panel.getAttribute("aria-labelledby") !== tab.id) {
        problems.push(`Missing or incorrectly labelled panel: ${tab.textContent}`);
      } else if (panel.hidden === selected || Boolean(panel.getClientRects().length) !== selected || (selected && !panel.textContent?.trim())) {
        problems.push(`Incorrect panel visibility or missing selected content: ${tab.textContent}`);
      }
    }
    return problems;
  });
  expect(errors).toEqual([]);
}

async function selectByKey(list: Locator, key: string, label: RegExp) {
  const selected = list.getByRole("tab", { selected: true });
  await selected.focus();
  await selected.press(key);
  const next = list.getByRole("tab", { selected: true });
  await expect(next).toHaveText(label);
  await expect(next).toBeFocused();
}

export async function settingsTabsJourney(page: Page, info: TestInfo, capture: Capture) {
  await modulesPage(page, info, capture);
  await packageFeedsPage(page, info, capture);

  // The app scrolls inside its viewport. Keep keyboard-state screenshots and also expose
  // actual panel content for visual review without changing the focused control.
  const read = async (name: string, target: Locator) => {
    const focused = await page.evaluateHandle(() => document.activeElement);
    await target.scrollIntoViewIfNeeded();
    await target.evaluate(element => {
      for (let parent = element.parentElement; parent; parent = parent.parentElement) parent.scrollLeft = 0;
    });
    await expect(target).toBeInViewport();
    expect(await focused.evaluate(element => element === document.activeElement)).toBe(true);
    await capture(page, info, name);
    await focused.dispose();
  };
  await page.goto("/settings/feature-management");
  const section = page.locator(".feature-management-page:visible");
  const hosts = section.getByRole("tablist", { name: "Hosts", exact: true });
  await expect(hosts).toBeVisible();
  for (const host of ["studio", "server"]) {
    await selectByKey(hosts, host === "studio" ? "Home" : "End", new RegExp(`^${host}`, "i"));
    await expect(section.getByRole("button", { name: /^Refresh/ }).first()).toBeEnabled();
    await assertLinkedTabs(section);
    await capture(page, info, `features-${host}`);
    // Feature management opens on its Capabilities overview (#5338); the feature list is the All features view.
    await section.getByRole("navigation", { name: "Feature views", exact: true }).getByRole("button", { name: "All features", exact: true }).click();
    const feature = section.locator(".feature-management-feature-button").first();
    await read(`features-${host}-list-content`, feature);
    await feature.click();
    await read(`features-${host}-inspector-content`, section.locator(".feature-management-inspector-heading"));
  }
  const pattern = /\/modularity\/features(?:\?.*)?$/;
  await page.route(pattern, route => route.fulfill({ status: 503, contentType: "application/problem+json", body: JSON.stringify({ title: "Acceptance catalog unavailable", status: 503 }) }));
  try {
    await section.getByRole("button", { name: "Refresh features", exact: true }).click();
    const panel = section.locator(".feature-management-host-panel");
    const alert = panel.locator(":scope > .studio-alert[data-tone='danger']");
    await expect(alert).toBeVisible();
    await info.attach("controlled-catalog-error", { body: "Injected HTTP 503 at the selected feature catalog request to inspect feedback spacing and recovery; this is a controlled UI fault, not an observed backend outage.", contentType: "text/plain" });
    const gap = await panel.evaluate(element => ({
      actual: element.querySelector(".feature-management-layout")!.getBoundingClientRect().top - element.querySelector(".studio-alert[data-tone='danger']")!.getBoundingClientRect().bottom,
      expected: parseFloat(getComputedStyle(element.parentElement!).rowGap)
    }));
    expect(gap.expected).toBeGreaterThan(0);
    expect(gap.actual, "Feature feedback must retain the page gap").toBeCloseTo(gap.expected, 1);
    await assertLinkedTabs(section);
    await capture(page, info, "features-error");
  } finally { await page.unroute(pattern); }
  await section.getByRole("button", { name: "Refresh features", exact: true }).click();
  await expect(section.locator(".feature-management-host-panel > .studio-alert[data-tone='danger']")).toHaveCount(0);
  await expect(section.getByRole("button", { name: "Refresh features", exact: true })).toBeEnabled();
  await assertLinkedTabs(section);
  await page.addScriptTag({ content: axe.source });
  const violations = await section.evaluate(async element => {
    const result = await (window as unknown as Window & { axe: typeof axe }).axe.run(element, { runOnly: { type: "rule", values: ["aria-valid-attr-value"] } });
    return result.violations.map(violation => violation.id);
  });
  expect(violations).toEqual([]);
}

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;

async function selectHost(page: Page, list: Locator, host: "Server" | "Studio") {
  await selectByKey(list, host === "Server" ? "Home" : "End", new RegExp(`^${host}$`));
  await expect(page).toHaveURL(new RegExp(`host=${host.toLowerCase()}`));
}

// The owned Studio host has no management key for the server, so the server's views explain how to connect it.
const notConnected = "The server is not connected";

async function modulesPage(page: Page, info: TestInfo, capture: Capture) {
  await page.goto("/settings/modules?host=studio");
  const hosts = page.getByRole("tablist", { name: "Modules views", exact: true });
  await selectHost(page, hosts, "Server");
  await expect(page.getByRole("heading", { name: notConnected })).toBeVisible();
  await capture(page, info, "modules-server");
  await selectHost(page, hosts, "Studio");
  const table = page.getByRole("table");
  await expect(table.getByRole("row").nth(1)).toBeVisible();
  await capture(page, info, "modules-studio");

  // A module far down the list still opens at the top of its page.
  await table.getByRole("row").last().getByRole("cell").first().click();
  await expect(page.locator(".studio-detail-page").getByRole("heading", { level: 2 })).toBeInViewport({ ratio: 1 });
  await page.getByRole("navigation", { name: "Breadcrumb" }).getByRole("link", { name: "Modules", exact: true }).click();
  await expect(table.getByRole("row").last()).toBeFocused();
  await expect(table.getByRole("row").last()).toBeInViewport({ ratio: 1 });
  await page.getByRole("searchbox", { name: "Search modules" }).fill("Elsa.Studio.Workflows");
  const module = table.getByRole("row").filter({ hasText: "Workflows" }).first();
  await module.getByRole("cell").first().click();
  await expect(page.getByRole("heading", { name: "Details", exact: true })).toBeVisible();
  await capture(page, info, "module-detail");
  await page.getByRole("button", { name: "Manifest", exact: true }).click();
  await page.getByRole("region", { name: "Manifest", exact: true }).scrollIntoViewIfNeeded();
  await capture(page, info, "module-manifest");
  await page.getByRole("navigation", { name: "Breadcrumb" }).getByRole("link", { name: "Modules", exact: true }).click();
  await expect(hosts.getByRole("tab", { selected: true })).toHaveText("Studio");
}

async function packageFeedsPage(page: Page, info: TestInfo, capture: Capture) {
  await page.goto("/settings/package-feeds?host=studio");
  const hosts = page.getByRole("tablist", { name: "Hosts", exact: true });
  await selectHost(page, hosts, "Server");
  await expect(page.getByRole("heading", { name: notConnected })).toBeVisible();
  await capture(page, info, "feeds-server");
  await selectHost(page, hosts, "Studio");
  const feeds = page.getByRole("region", { name: "Feeds table" });
  await expect(feeds).toBeVisible();
  const refresh = page.getByRole("button", { name: "Refresh package feeds", exact: true });
  await expect(refresh).toHaveCSS("width", "32px");
  await expect(refresh).toHaveCSS("height", "32px");
  await capture(page, info, "feeds-studio");

  const actions = feeds.getByRole("button", { name: /^Actions for / }).first();
  const chooseAction = async (name: string) => {
    await actions.click();
    await page.getByRole("menuitem", { name, exact: true }).click();
  };
  await chooseAction("Edit");
  const editor = page.getByRole("dialog", { name: /^Edit / });
  await expect(editor).toBeVisible();
  await capture(page, info, "feeds-edit-dialog");
  await editor.getByRole("button", { name: "Cancel", exact: true }).click();
  await expect(editor).toBeHidden();
  await expect(actions).toBeFocused();

  await chooseAction("Delete");
  const confirmation = page.getByRole("dialog", { name: "Delete feed?", exact: true });
  await confirmation.getByRole("button", { name: "Cancel", exact: true }).click();
  await expect(confirmation).toBeHidden();
  await expect(actions).toBeFocused();

  // An unsaved number is kept while the user looks around on the page, and Discard restores the saved one.
  const keep = page.getByLabel("Old versions to keep of each package");
  const saved = await keep.inputValue();
  await keep.fill(saved === "7" ? "8" : "7");
  await expect(page.getByRole("button", { name: "Save", exact: true })).toBeEnabled();
  await capture(page, info, "feeds-unsaved");
  await page.getByRole("button", { name: "Discard", exact: true }).click();
  await expect(keep).toHaveValue(saved);
}
