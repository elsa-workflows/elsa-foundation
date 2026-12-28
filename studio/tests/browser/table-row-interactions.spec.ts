import { expect, test, type Locator, type Page, type TestInfo } from "@playwright/test";

test.use({ trace: "on" });

/** The row's background once its hover transition has ended. */
const settledBackground = (row: Locator) => row.evaluate(async element => {
  await Promise.all(element.getAnimations().map(animation => animation.finished));
  return getComputedStyle(element).backgroundColor;
});

async function feedback(page: Page, row: Locator, name: Locator | undefined, info: TestInfo, prefix = "") {
  await expect(row).toBeVisible();
  // The wide layout comes last: resizing right before the Tab round trip lets a late-mounting resize handle take the focus.
  for (const width of [390, 1440]) {
    await page.setViewportSize({ width, height: 900 });
    await page.mouse.move(0, 0);
    const resting = await settledBackground(row);
    if (name) await expect(name).toHaveCSS("background-color", "rgba(0, 0, 0, 0)");
    const cell = row.locator(':scope > [role="cell"]:visible, :scope > td:visible').nth(1);
    await cell.hover();
    await expect.poll(() => settledBackground(row)).not.toBe(resting);
    const hovered = await settledBackground(row);
    await expect(row).toHaveCSS("cursor", "pointer");
    await page.screenshot({ path: info.outputPath(`${prefix}cell-hover-${width}.png`) });
    if (name) {
      await name.hover();
      expect(await settledBackground(row)).toBe(hovered);
      await expect(name).toHaveCSS("background-color", "rgba(0, 0, 0, 0)");
      await page.screenshot({ path: info.outputPath(`${prefix}name-hover-${width}.png`) });
    }
  }
  await row.focus();
  await page.keyboard.press("Tab");
  await page.keyboard.press("Shift+Tab");
  await expect(row).toBeFocused();
  await expect(row).toHaveCSS("outline-style", "solid");
  await page.screenshot({ path: info.outputPath(`${prefix}keyboard-focus.png`) });
  await info.attach(`${prefix}row-accessibility.yml`, { body: await row.ariaSnapshot(), contentType: "text/yaml" });
}

for (const theme of ["light", "dark"]) {
  test(`collection table header has the shared size in ${theme}`, async ({ page }) => {
    await page.goto(`/row-interactions.html?view=decisions&theme=${theme}`);
    const header = page.getByRole("table", { name: "Decisions", exact: true }).getByRole("columnheader").first();
    const size = (token: string) => page.evaluate(name => getComputedStyle(document.documentElement).getPropertyValue(name).trim(), token);
    await expect(header).toHaveCSS("height", await size("--studio-table-header-height"));
    await expect(header).toHaveCSS("font-size", await size("--studio-label-size"));
  });

  test(`collection search keeps a full-height caret in ${theme}`, async ({ page }, info) => {
    for (const view of ["questions", "dashboards"]) {
      await page.goto(`/row-interactions.html?view=${view}&theme=${theme}`);
      const input = page.getByRole("searchbox", { name: `Search ${view}` });
      const shell = input.locator("..");
      await input.focus();
      await expect(input).toBeFocused();

      const geometry = await input.evaluate(element => {
        const fontSize = Number.parseFloat(getComputedStyle(element).fontSize);
        const inputStyle = getComputedStyle(element);
        const shell = element.parentElement!;
        const shellStyle = getComputedStyle(shell);
        const rootStyle = getComputedStyle(document.documentElement);
        return {
          inputHeight: element.getBoundingClientRect().height,
          fontSize,
          expectedFontSize: Number.parseFloat(rootStyle.getPropertyValue("--studio-body-size")),
          caretColor: inputStyle.caretColor,
          textColor: inputStyle.color,
          supportsCaretAnimation: CSS.supports("caret-animation", "manual"),
          caretAnimation: inputStyle.getPropertyValue("caret-animation"),
          shellHeight: shell.getBoundingClientRect().height,
          expectedShellHeight: Number.parseFloat(rootStyle.getPropertyValue("--studio-control-height")),
          outlineStyle: shellStyle.outlineStyle,
          outlineWidth: shellStyle.outlineWidth
        };
      });
      expect(geometry.inputHeight + 0.1).toBeGreaterThanOrEqual(geometry.fontSize * 1.4);
      expect(geometry.fontSize).toBeGreaterThanOrEqual(geometry.expectedFontSize - 0.1);
      expect(geometry.caretColor).toBe(geometry.textColor);
      if (geometry.supportsCaretAnimation) expect(geometry.caretAnimation).toBe("manual");
      expect(geometry.shellHeight).toBe(geometry.expectedShellHeight);
      expect(geometry.outlineStyle).toBe("solid");
      expect(geometry.outlineWidth).toBe("2px");
      await info.attach(`${view}-search-caret-${theme}.png`, { body: await page.screenshot({ caret: "initial" }), contentType: "image/png" });

      await page.setViewportSize({ width: 390, height: 900 });
      await input.fill("Purchase approval");
      await input.press("Enter");
      await expect(input).toHaveValue("Purchase approval");
      await expect(page.getByText("Purchase approval", { exact: true }).first()).toBeVisible();
      expect(await shell.evaluate(element => element.getBoundingClientRect().right <= window.innerWidth)).toBe(true);
    }
  });

  for (const view of ["decisions", "questions", "dashboards"]) {
    test(`${view} rows share feedback and activation in ${theme}`, async ({ page }, info) => {
      await page.goto(`/row-interactions.html?view=${view}&theme=${theme}`);
      const row = page.locator("[data-studio-row-interactive]").first();
      await feedback(page, row, row.locator(".studio-row-link"), info);
      const destination = page.getByRole("status", { name: "Opened destination" });
      for (const key of ["Enter", "Space"]) {
        await row.press(key);
        await expect(destination).not.toBeEmpty();
      }
      const expected = await destination.innerText();
      await page.reload();
      await row.locator("td").nth(1).click();
      await expect(destination).toHaveText(expected);
    });
  }

  test(`workflow definition rows open the workflow in ${theme}`, async ({ page }, info) => {
    await page.addInitScript(theme => localStorage.setItem("elsa-studio-theme-mode", theme), theme);
    await page.goto("/studio-look.html?screen=list");
    const row = page.getByRole("table", { name: "Workflow definitions" }).getByRole("row").nth(1);
    await feedback(page, row, row.locator(".studio-row-link"), info);
    await row.getByRole("checkbox").check();
    await expect(page.locator("html")).not.toHaveAttribute("data-row-destination");
    await row.getByRole("cell").nth(1).click();
    await expect(page.locator("html")).toHaveAttribute("data-row-destination", "collect-payment");
  });

  test(`run rows open their run in ${theme}`, async ({ page }, info) => {
    await page.addInitScript(theme => localStorage.setItem("elsa-studio-theme-mode", theme), theme);
    await page.goto("/studio-look.html?screen=runs");
    const row = page.getByRole("table", { name: "Runs", exact: true }).locator("[data-studio-row-interactive]").first();
    await feedback(page, row, row.locator(".studio-row-link"), info);
    await row.press("Space");
    await expect(page.locator("html")).toHaveAttribute("data-row-destination", /\/workflows\/instances\/run_/);
  });

  test(`task and form rows open their details in ${theme}`, async ({ page }, info) => {
    await page.goto(`/user-tasks-ux.html?theme=${theme}`);
    let row = page.getByRole("table", { name: "User tasks", exact: true }).locator("[data-studio-row-interactive]").first();
    await feedback(page, row, row.locator(".studio-row-link"), info, "task-");
    await row.press("Enter");
    await expect(page.getByRole("region", { name: /^Review purchase request/ })).toBeVisible();
    await page.addInitScript(theme => localStorage.setItem("elsa-studio-theme-mode", theme), theme);
    await page.goto("/form-designer.html");
    row = page.getByRole("table", { name: "Task forms", exact: true }).locator("[data-studio-row-interactive]").first();
    await feedback(page, row, row.locator(".studio-row-link"), info, "form-");
    await row.locator("td").nth(1).click();
    await expect(page.getByRole("region", { name: "Contact form", exact: true })).toBeVisible();
  });

  test(`secret rows open without triggering actions in ${theme}`, async ({ page }, info) => {
    await page.addInitScript(theme => localStorage.setItem("elsa-studio-theme-mode", theme), theme);
    await page.goto("/secret-scopes.html?scenario=editor");
    const row = page.getByRole("table", { name: "Secrets" }).locator("[data-studio-row-interactive]").first();
    await feedback(page, row, row.locator(".studio-row-link"), info);
    await row.getByRole("button", { name: /^Copy / }).first().click();
    await expect(page.getByRole("table", { name: "Secrets" })).toBeVisible();
    await row.locator("td").nth(1).click();
    await expect(page.locator(".studio-detail-page")).toBeVisible();
    await expect(page.getByTestId("secret-mutation-requests")).toHaveText("0");
  });

  test(`backend rows open details in ${theme}`, async ({ page }, info) => {
    await page.addInitScript(theme => localStorage.setItem("elsa-studio-theme-mode", theme), theme);
    await page.route("**/authoring/capabilities", route => route.fulfill({ json: { capabilities: [] } }));
    await page.goto("/backendConnections.html");
    const row = page.getByRole("table", { name: "Backends", exact: true }).locator("[data-studio-row-interactive]").first();
    const name = await row.locator("td").first().innerText();
    await feedback(page, row, undefined, info);
    await row.press("Space");
    await expect(page.getByRole("heading", { name, exact: true })).toBeVisible();
  });

  test(`trace rows preserve selection and table semantics in ${theme}`, async ({ page }, info) => {
    await page.goto(`/row-interactions.html?view=traces&theme=${theme}`);
    const table = page.getByRole("table", { name: "Trace summaries", exact: true });
    const rows = table.locator("[data-studio-row-interactive]");
    const row = rows.nth(1);
    await expect(rows.first()).toHaveAttribute("aria-selected", "true");
    await expect(row.getByRole("cell")).toHaveCount(6);
    await feedback(page, row, undefined, info);
    await row.press("Enter");
    await expect(row).toHaveAttribute("aria-selected", "true");
    await expect(rows.first()).toHaveAttribute("aria-selected", "false");
    await rows.first().press("Space");
    await expect(rows.first()).toHaveAttribute("aria-selected", "true");
  });
}
