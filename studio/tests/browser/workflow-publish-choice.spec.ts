import { expect, test, type Page } from "@playwright/test";

test("publishes directly without opening the review dialog when the target is clear", async ({ page }) => {
  await page.goto("/?mode=workflow-publish-choice");

  await expectDirectPublication(page, () => choosePublishMode(page, "Publish"));
  const calls = await readApiCalls(page);
  expect(calls.filter(call => call.method === "PUT" && call.path.endsWith("/drafts/draft-browser"))).toHaveLength(1);
  expect(calls.filter(call => call.method === "POST" && call.path.endsWith("/promote"))).toHaveLength(1);
  expect(calls.filter(call => call.method === "POST" && call.path === "/publishing/workflows/version-2/publish")).toHaveLength(1);
});

test("Review & publish opens the real review before saving or publishing", async ({ page }) => {
  await page.goto("/?mode=workflow-publish-choice");

  await page.getByRole("button", { name: "Review & publish", exact: true }).click();

  const review = page.getByRole("dialog", { name: "Publish workflow" });
  await expect(review).toBeVisible();
  await expect(review).toContainText("Ready to publish");
  const callsBeforePublish = await readApiCalls(page);
  expect(callsBeforePublish.filter(call => call.method === "PUT")).toHaveLength(0);
  expect(callsBeforePublish.filter(call => call.method === "POST" && call.path.endsWith("/promote"))).toHaveLength(0);
  expect(callsBeforePublish.filter(call => call.method === "POST" && call.path.endsWith("/publish"))).toHaveLength(0);

  await review.getByRole("button", { name: "Publish", exact: true }).click();

  const success = page.getByRole("dialog", { name: "Published" });
  await expect(success).toContainText("Version 2.0.0 is active in default.");
  const calls = await readApiCalls(page);
  expect(calls.filter(call => call.method === "PUT" && call.path.endsWith("/drafts/draft-browser"))).toHaveLength(1);
  expect(calls.filter(call => call.method === "POST" && call.path.endsWith("/promote"))).toHaveLength(1);
  expect(calls.filter(call => call.method === "POST" && call.path === "/publishing/workflows/version-2/publish")).toHaveLength(1);
});

test("returns focus to Review & publish when Close or Escape dismisses the Published confirmation", async ({ page }) => {
  await page.goto("/?mode=workflow-publish-choice");
  const trigger = page.getByRole("button", { name: "Review & publish", exact: true });

  await trigger.click();
  await page.getByRole("dialog", { name: "Publish workflow" }).getByRole("button", { name: "Publish", exact: true }).click();
  const success = page.getByRole("dialog", { name: "Published" });
  await expect(success).toContainText("Version 2.0.0 is active in default.");
  await success.getByRole("button", { name: "Close", exact: true }).click();
  await expect(success).toHaveCount(0);
  await expect(trigger).toBeFocused();

  await trigger.click();
  await page.getByRole("dialog", { name: "Publish workflow" }).getByRole("button", { name: "Publish", exact: true }).click();
  const again = page.getByRole("dialog", { name: "Published" });
  // Neither Close nor Escape works until the editor has refreshed.
  await expect(again.getByRole("button", { name: "Close", exact: true })).toBeEnabled();
  await page.keyboard.press("Escape");
  await expect(again).toHaveCount(0);
  await expect(trigger).toBeFocused();
});

test("lets Run and Test Run work on the first click after Review & publish", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto("/?mode=workflow-publish-choice");

  await page.getByRole("button", { name: "Review & publish", exact: true }).click();
  await page.getByRole("dialog", { name: "Publish workflow" }).getByRole("button", { name: "Publish", exact: true }).click();

  const success = page.getByRole("dialog", { name: "Published" });
  await expect(success).toContainText("Version 2.0.0 is active in default.");
  await expect(page.getByRole("button", { name: "Close", exact: true })).toBeVisible();
  await expect(page.getByRole("status").filter({ hasText: /^Version 2\.0\.0 active in default$/ })).toBeVisible();
  await expect(page.locator(".wf-dialog-backdrop")).toHaveAttribute("data-pass-through", "");
  await expect(page.locator(".wf-dialog-backdrop")).toHaveCSS("pointer-events", "none");

  await page.getByRole("button", { name: "Test Run", exact: true }).click();
  await expect(page.getByText("Started test-run", { exact: true })).toBeVisible();

  await page.getByRole("button", { name: "Run", exact: true }).click();
  await expect(page.getByText("Started run", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Run", exact: true })).toBeFocused();
  await expect(page.getByRole("button", { name: "Review & publish", exact: true })).not.toBeFocused();
});

test("remembers Publish across reload without starting another publication", async ({ page }) => {
  await page.goto("/?mode=workflow-publish-choice");

  await expectDirectPublication(page, () => choosePublishMode(page, "Publish"));
  await expect(page.getByRole("button", { name: "Publish", exact: true })).toBeVisible();
  const mutationCountBeforeReload = (await readApiCalls(page)).filter(isMutationRequest).length;

  await page.reload();

  await expect(page.getByRole("button", { name: "Publish", exact: true })).toBeVisible();
  await expect(page.getByRole("dialog")).toHaveCount(0);
  expect((await readApiCalls(page)).filter(isMutationRequest)).toHaveLength(0);
  expect(mutationCountBeforeReload).toBe(3);

  const primary = page.getByRole("button", { name: "Publish", exact: true });
  await expectDirectPublication(page, () => primary.press("Enter"));
  await expect(primary).toBeFocused();
  expect((await readApiCalls(page)).filter(isMutationRequest)).toEqual([
    { method: "PUT", path: "/design/workflows/drafts/draft-browser" },
    { method: "POST", path: "/design/workflows/drafts/draft-browser/promote" },
    { method: "POST", path: "/publishing/workflows/version-2/publish" }
  ]);
});

test("falls back to review when the direct publication preflight finds a trigger conflict", async ({ page }) => {
  await page.goto("/?mode=workflow-publish-choice&outcome=conflict");

  await choosePublishMode(page, "Publish");

  const review = page.getByRole("dialog", { name: "Publish workflow" });
  await expect(review).toBeVisible();
  await expect(review.getByRole("alert")).toContainText("These triggers are already in use");
  await expect(review.getByRole("alert")).toContainText("1 trigger conflicts with channel default.");
  await expect(review.getByRole("alert")).toContainText("GET /orders/{id}");
  await expect(review.getByRole("alert").locator(".wf-publication-selection")).toHaveText("http:GET:/orders");
  await review.getByRole("button", { name: "Technical details", exact: true }).click();
  await expect(review.locator(".studio-technical-details")).toContainText("GET /orders/{id}");
  await expect(review.locator(".studio-technical-details")).toContainText("http:GET:/orders");
  await expect(review).toContainText("channel default");
  const calls = await readApiCalls(page);
  expect(calls.filter(call => call.method === "PUT")).toHaveLength(0);
  expect(calls.filter(call => call.method === "POST" && call.path.endsWith("/promote"))).toHaveLength(0);
  expect(calls.filter(call => call.method === "POST" && call.path.endsWith("/publish"))).toHaveLength(0);
});

test("recovers a failed direct activation by retrying the retained promoted version", async ({ page }) => {
  await page.goto("/?mode=workflow-publish-choice&outcome=publish-failure");

  await choosePublishMode(page, "Publish");

  const recovery = page.getByRole("dialog", { name: "Couldn’t publish" });
  await expect(recovery).toContainText("Version 2.0.0 was retained. Channel default was not activated.");
  await recovery.getByRole("button", { name: "Retry publication" }).click();

  await expect(page.getByRole("dialog", { name: "Published" })).toContainText("Version 2.0.0 is active in default.");
  const calls = await readApiCalls(page);
  expect(calls.filter(call => call.method === "PUT" && call.path.endsWith("/drafts/draft-browser"))).toHaveLength(1);
  expect(calls.filter(call => call.method === "POST" && call.path.endsWith("/promote"))).toHaveLength(1);
  expect(calls.filter(call => call.method === "POST" && call.path === "/publishing/workflows/version-2/publish")).toHaveLength(2);
});

async function expectDirectPublication(page: Page, publish: () => Promise<void>) {
  // A review that opens and closes before activation would escape a final visibility check.
  const stopWatching = await page.evaluateHandle(() => {
    const selector = '[role="dialog"]';
    let opened = document.querySelector(selector) !== null;
    const recordOpenings = (records: MutationRecord[]) => {
      opened ||= records.some(record => Array.from(record.addedNodes).some(node =>
        node instanceof Element && (node.matches(selector) || node.querySelector(selector) !== null)));
    };
    const observer = new MutationObserver(recordOpenings);
    observer.observe(document.body, { childList: true, subtree: true });
    return () => {
      recordOpenings(observer.takeRecords());
      observer.disconnect();
      return opened;
    };
  });

  try {
    await publish();
    await expect(page.getByRole("status").filter({ hasText: /^Version 2\.0\.0 active in default$/ })).toBeVisible();
    await expect(page.getByRole("dialog")).toHaveCount(0);
    expect(await stopWatching.evaluate(finish => finish()), "Direct publish never opens a review dialog").toBe(false);
  } finally {
    await stopWatching.dispose();
  }
}

async function choosePublishMode(page: Page, label: "Publish" | "Review & publish") {
  await page.getByRole("button", { name: "Publish options", exact: true }).click();
  await page.getByRole("menu", { name: "Publish action" })
    .getByRole("menuitemradio", { name: label, exact: true })
    .click();
}

async function readApiCalls(page: Page) {
  const text = await page.getByTestId("workflow-publish-api-log").textContent() ?? "";
  return text.split(/\r?\n/).filter(Boolean).map(line => {
    const separator = line.indexOf(" ");
    return { method: line.slice(0, separator), path: line.slice(separator + 1) };
  });
}

function isMutationRequest(call: { method: string; path: string }) {
  return call.method === "PUT" || call.path.endsWith("/promote") || call.path.endsWith("/publish");
}
