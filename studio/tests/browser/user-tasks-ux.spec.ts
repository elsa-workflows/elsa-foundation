import { expect, test } from "@playwright/test";

for (const width of [360, 1440]) for (const theme of ["light", "dark"]) {
  test(`User Tasks collection and details ${width}px ${theme}`, async ({ page }, info) => {
    await page.setViewportSize({ width, height: 1000 });
    await page.goto(`/user-tasks-ux.html?empty&theme=${theme}`);
    await expect(page.getByRole("heading", { name: "No tasks yet", exact: true })).toBeVisible();
    await expect(page.locator("html")).toHaveAttribute("data-theme-mode", theme);
    await expect(page.locator("aside")).toHaveCount(0);
    const region = page.locator(".studio-collection-empty");
    const frame = (await region.boundingBox())!;
    expect(frame.width).toBeGreaterThan(width - 70);
    expect(frame.height).toBeGreaterThanOrEqual(140);
    expect(await region.evaluate(node => getComputedStyle(node).borderTopStyle)).toBe("solid");
    const search = page.getByRole("searchbox", { name: "Search tasks", exact: true });
    expect((await search.boundingBox())!.width).toBeGreaterThan(200);
    await page.screenshot({ path: info.outputPath("empty.png"), fullPage: true });
    await page.goto(`/user-tasks-ux.html?two&theme=${theme}&backend=legacy`);
    const link = page.getByRole("link", { name: /^Review purchase request/ });
    await expect(link).toBeVisible();
    await page.getByRole("searchbox", { name: "Search tasks", exact: true }).fill("missing");
    await expect(page.getByRole("heading", { name: "No tasks match your search", exact: true })).toBeVisible();
    await page.getByRole("button", { name: "Clear search", exact: true }).last().press("Enter");
    await expect(link).toBeVisible();
    await link.press("Enter");
    const detail = page.getByRole("region", { name: /^Review purchase request/ });
    await expect(detail.getByRole("heading", { name: /^Review purchase request/ })).toBeFocused();
    expect(new URL(page.url()).searchParams.get("backend")).toBe("legacy");
    await detail.getByRole("textbox", { name: "Note" }).fill("Reviewed with keyboard");
    await expect(detail.getByRole("button", { name: "Approve", exact: true })).toBeEnabled();
    await expect(page.getByRole("searchbox", { name: "Search tasks", exact: true })).toHaveCount(0);
    await expect(page.getByRole("table", { name: "User tasks", exact: true })).toHaveCount(0);
    await expect(page.getByRole("link", { name: "Approve travel request", exact: true })).toHaveCount(0);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await page.screenshot({ path: info.outputPath("task-detail.png"), fullPage: true });
    page.once("dialog", dialog => dialog.dismiss());
    await page.getByRole("navigation", { name: "Breadcrumb", exact: true }).getByRole("button", { name: "User tasks", exact: true }).press("Enter");
    await expect(detail.getByRole("textbox", { name: "Note" })).toHaveValue("Reviewed with keyboard");
    page.once("dialog", dialog => dialog.accept());
    await page.getByRole("navigation", { name: "Breadcrumb", exact: true }).getByRole("button", { name: "User tasks", exact: true }).press("Enter");
    await expect(detail).toHaveCount(0); await expect(link).toBeFocused();
  });
}

for (const width of [360, 1280]) for (const theme of ["light", "dark"]) {
  test(`empty User Tasks inbox uses the shared panel at ${width}px ${theme}`, async ({ page }, info) => {
    await page.setViewportSize({ width, height: 900 });
    await page.goto(`/user-tasks-ux.html?empty&theme=${theme}`);
    await expect(page.getByRole("heading", { name: "No tasks yet", exact: true })).toBeVisible();
    const empty = page.locator(".studio-collection-empty");
    await expect(empty).toBeVisible();
    expect((await empty.boundingBox())!.width).toBeGreaterThan(width - 64);
    expect((await empty.boundingBox())!.height).toBeGreaterThanOrEqual(140);
    await expect(empty).toHaveCSS("border-top-style", "solid");
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await page.screenshot({ path: info.outputPath("tasks-empty.png"), fullPage: true });
  });
}

test("User Tasks distinguish denied and failed requests from an empty inbox", async ({ page }) => {
  for (const [query, reason] of [["denied", "You don't have permission to view tasks."], ["error", "The server is unavailable. Please try again."]]) {
    await page.goto(`/user-tasks-ux.html?${query}`);
    await expect(page.getByRole("heading", { name: "Tasks could not be loaded", exact: true })).toBeVisible();
    await expect(page.getByText(reason, { exact: true })).toBeVisible();
    await expect(page.getByRole("heading", { name: "No tasks yet", exact: true })).toHaveCount(0);
    await expect(page.locator("aside")).toHaveCount(0);
  }
});

test("a standalone task retains an unconfirmed response and prevents leaving until resolved", async ({ page }) => {
  await page.goto("/user-tasks-ux.html?two&ambiguous&manage&task=purchase");
  const detail = page.getByRole("region", { name: /^Review purchase request/ });
  await detail.getByRole("textbox", { name: /^Note/ }).fill("Keep this exact response");
  await detail.getByRole("button", { name: "Approve", exact: true }).click();
  await expect(detail.getByRole("button", { name: "Retry Approve", exact: true })).toBeVisible();
  await expect(page.getByRole("navigation", { name: "Breadcrumb", exact: true }).getByRole("button", { name: "User tasks", exact: true })).toBeDisabled();
  await detail.getByRole("button", { name: "Task actions", exact: true }).click();
  await expect(page.getByRole("menuitem", { name: "Reassign task", exact: true })).toBeDisabled();
  await expect(page.getByRole("searchbox", { name: "Search tasks", exact: true })).toHaveCount(0);
  await expect(page.getByRole("link", { name: "Approve travel request", exact: true })).toHaveCount(0);
  await expect(detail.getByRole("textbox", { name: /^Note/ })).toHaveValue("Keep this exact response");
  await detail.getByRole("button", { name: "Retry Approve", exact: true }).click();
  const sent = await page.evaluate(() => (window as unknown as { taskRequests: unknown[] }).taskRequests);
  expect(sent).toHaveLength(2); expect(sent[1]).toEqual(sent[0]);
});

for (const width of [360, 1280]) {
  test(`task history stays out of the response until requested at ${width}px`, async ({ page }, info) => {
    await page.setViewportSize({ width, height: 900 });
    await page.goto("/user-tasks-ux.html?task=purchase");
    const detail = page.getByRole("region", { name: /^Review purchase request/ });
    const response = detail.getByRole("region", { name: "Task response", exact: true });
    const note = response.getByRole("textbox", { name: "Note" });
    await note.fill("Keep this response while inspecting history");
    await page.screenshot({ path: info.outputPath("task-workspace.png"), fullPage: true });
    const historyButton = detail.getByRole("button", { name: "History", exact: true });
    await expect(historyButton).toHaveAttribute("aria-expanded", "false");
    await historyButton.click();
    const history = page.getByRole("dialog", { name: "Task history", exact: true });
    await expect(history).toContainText("created");
    await expect(note).toHaveCount(0); // Modal history hides the response from assistive technology.
    await page.screenshot({ path: info.outputPath("task-history.png"), fullPage: true });
    const bounds = (await history.boundingBox())!;
    expect(Math.abs(bounds.x + bounds.width / 2 - width / 2)).toBeLessThan(2);
    expect(bounds.y).toBeGreaterThanOrEqual(0);
    expect(bounds.y + bounds.height).toBeLessThanOrEqual(900);
    await page.keyboard.press("Escape");
    await expect(history).toBeHidden();
    await expect(historyButton).toBeFocused();
    await expect(historyButton).toHaveAttribute("aria-expanded", "false");
    await expect(note).toHaveValue("Keep this response while inspecting history");
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  });
}

test("reassignment stays permission-gated and reports errors before closing on success", async ({ page }) => {
  await page.goto("/user-tasks-ux.html?task=purchase");
  await expect(page.getByRole("button", { name: "Refresh task", exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Task actions", exact: true })).toHaveCount(0);

  await page.goto("/user-tasks-ux.html?manage&reassign-error&task=purchase");
  await page.getByRole("button", { name: "Task actions" }).click();
  await page.getByRole("menuitem", { name: "Reassign task", exact: true }).click();
  let dialog = page.getByRole("dialog", { name: "Reassign task", exact: true });
  await dialog.getByRole("combobox", { name: "Assign to", exact: true }).selectOption({ label: "Bob Builder" });
  await dialog.getByRole("button", { name: "Reassign", exact: true }).click();
  await expect(dialog.getByRole("alert")).toContainText("Reassignment failed");
  await expect(dialog).toBeVisible();

  await page.goto("/user-tasks-ux.html?manage&task=purchase");
  await page.getByRole("button", { name: "Task actions" }).click();
  await page.getByRole("menuitem", { name: "Reassign task", exact: true }).click();
  dialog = page.getByRole("dialog", { name: "Reassign task", exact: true });
  await dialog.getByRole("combobox", { name: "Assign to", exact: true }).selectOption({ label: "Bob Builder" });
  await dialog.getByRole("button", { name: "Reassign", exact: true }).click();
  await expect(dialog).toBeHidden();
  await expect(page.getByRole("region", { name: /^Review purchase request/ })).toBeVisible();
  const sent = await page.evaluate(() => (window as unknown as { taskRequests: Record<string, unknown>[] }).taskRequests);
  expect(sent).toHaveLength(1);
  expect(sent[0]).toMatchObject({ revision: 1, assigneeId: "bob", groupId: null });
});

test("completed task responses remain framed and read-only without response actions", async ({ page }) => {
  await page.goto("/user-tasks-ux.html?completed&task=purchase");
  const detail = page.getByRole("region", { name: /^Review purchase request/ });
  const response = detail.getByRole("region", { name: "Task response", exact: true });
  await expect(response.getByRole("textbox", { name: "Note" })).toHaveValue("Saved response");
  await expect(response.getByRole("button", { name: "Approve", exact: true })).toHaveCount(0);
  await expect(detail.getByRole("button", { name: "History", exact: true })).toBeVisible();
});
