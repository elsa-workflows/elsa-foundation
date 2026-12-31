import { expect, test, type Page } from "@playwright/test";
import axe from "axe-core";
import { inspectorTab } from "../workflowEditor";

const modes = ["light", "dark", "high-contrast"] as const;

async function useMode(page: Page, mode: string) {
  await page.addInitScript(mode => {
    if (!localStorage.getItem("elsa-studio-theme-mode")) localStorage.setItem("elsa-studio-theme-mode", mode);
  }, mode);
}

async function openScreen(page: Page, screen: string, width = 1440) {
  await page.setViewportSize({ width, height: 960 });
  await page.goto(`/studio-look.html?screen=${screen}&visual-study=1${screen === "inspection" ? "&composition=sequence&host=instance&run-canvas=unique" : ""}`);
  if (screen === "appearance") await expect(page.getByRole("radiogroup", { name: "Mode", exact: true })).toBeVisible();
  if (screen === "list") await expect(page.getByRole("table", { name: "Workflow definitions", exact: true })).toBeVisible();
  if (screen === "runs") await expect(page.getByRole("table").first()).toBeVisible();
  if (screen === "templates") await expect(page.getByRole("heading", { name: "Workflow templates", level: 2, exact: true })).toBeVisible();
  if (screen === "logs") {
    await page.getByRole("row", { name: /Select Information structured log/ }).first().click();
    await expect(page.getByRole("complementary", { name: "Structured log details", exact: true })).toContainText("Request received");
  }
  if (screen === "inspection") {
    await page.getByRole("button", { name: "1. Notify buyer", exact: true }).click();
    await expect(page.getByRole("complementary", { name: "Run details panel", exact: true })).toContainText("Notify buyer");
  }
}

async function contrastViolations(page: Page) {
  await page.addScriptTag({ content: axe.source });
  return page.evaluate(async () => {
    await document.fonts.ready;
    await Promise.allSettled(document.getAnimations().filter(animation => animation.effect?.getComputedTiming().endTime !== Infinity).map(animation => animation.finished));
    const result = await (window as unknown as { axe: typeof axe }).axe.run(document.querySelector(".studio-shell")!, { runOnly: ["color-contrast"] });
    // axe files text in exactly the color of its background under "incomplete".
    const invisible = result.incomplete.flatMap(check => check.nodes.filter(node => node.any[0]?.data?.messageKey === "equalRatio"));
    return [...result.violations.flatMap(violation => violation.nodes), ...invisible].map(node => `${node.target.join(" ")}: ${node.failureSummary}`);
  });
}

for (const mode of modes) for (const screen of ["appearance", "list", "runs", "templates", "logs", "inspection"]) {
  test(`${screen} is readable in ${mode} and stays inside the page at phone width`, async ({ page }, info) => {
    await useMode(page, mode);
    await openScreen(page, screen);
    await expect(page.locator("html")).toHaveAttribute("data-theme-appearance", mode);
    expect(await contrastViolations(page)).toEqual([]);
    await page.screenshot({ path: info.outputPath(`${screen}-${mode}.png`) });
    await openScreen(page, screen, 320);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1)).toBe(true);
    await page.screenshot({ path: info.outputPath(`${screen}-${mode}-phone.png`) });
  });
}

async function resolveTokenColor(locator: ReturnType<Page["locator"]>, token: string) {
  return locator.evaluate((element, token) => {
    const probe = document.createElement("span");
    probe.style.backgroundColor = `var(${token})`;
    element.append(probe);
    const expected = getComputedStyle(probe).backgroundColor;
    probe.remove();
    return expected;
  }, token);
}

async function assertPrimaryButtonStates(page: Page) {
  const region = page.getByRole("region", { name: "Appearance", exact: true });
  await region.evaluate(element => {
    element.insertAdjacentHTML("beforeend",
      `<div data-primary-probe="" style="display:flex;gap:8px;padding:8px 0">
        <button type="button" class="studio-button" data-variant="primary">Save changes</button>
        <button type="button" class="studio-button" data-variant="primary" disabled>Save disabled</button>
      </div>`);
  });
  const primary = region.getByRole("button", { name: "Save changes", exact: true });
  const disabled = region.getByRole("button", { name: "Save disabled", exact: true });
  const restToken = await resolveTokenColor(primary, "--studio-action-primary-bg");
  const hoverToken = await resolveTokenColor(primary, "--studio-action-primary-bg-hover");
  expect(hoverToken).not.toBe(restToken);
  await expect(primary).toHaveCSS("background-color", restToken);
  await expect(disabled).toHaveCSS("background-color", restToken);
  await expect(disabled).toHaveCSS("opacity", "0.45");
  expect(await contrastViolations(page)).toEqual([]);
  await primary.hover();
  await expect(primary).toHaveCSS("background-color", hoverToken);
  expect(await contrastViolations(page)).toEqual([]);
}

for (const mode of modes) test(`a module's plain fields and primary actions are readable in ${mode} and show focus`, async ({ page }) => {
  await useMode(page, mode);
  await openScreen(page, "appearance");
  await page.getByRole("region", { name: "Appearance", exact: true }).evaluate(element => element.insertAdjacentHTML("beforeend",
    `<input aria-label="Plain input" value="Typed text"><textarea aria-label="Plain text area">Typed text</textarea>`));
  await assertPrimaryButtonStates(page);
  await page.getByRole("combobox").focus();
  await page.keyboard.press("Shift+Tab");
  await expect(page.locator("[role='radio']:focus")).toHaveCSS("outline-style", "solid");
});

for (const brand of ["#0f766e", "#facc15", "#f97316", "#111827", "#f5f5f5"]) for (const mode of modes) {
  test(`brand color ${brand} keeps ${mode} readable`, async ({ page }) => {
    await useMode(page, mode);
    await page.addInitScript(accentColor => { window.__ELSA_STUDIO_RUNTIME__ = { branding: { accentColor } }; }, brand);
    for (const screen of ["appearance", "templates"]) {
      await openScreen(page, screen);
      await expect(page.locator("html")).toHaveAttribute("data-studio-brand", "");
      await expect(page.locator("html")).toHaveAttribute("data-theme-appearance", mode);
      if (screen === "appearance") await assertPrimaryButtonStates(page);
      else expect(await contrastViolations(page)).toEqual([]);
    }
  });
}

for (const mode of ["light", "dark"] as const) test(`primary buttons keep a bright brand color in ${mode} and stay readable on every hue`, async ({ page }) => {
  await useMode(page, mode);
  await page.addInitScript(() => { window.__ELSA_STUDIO_RUNTIME__ = { branding: { accentColor: "#facc15" } }; });
  await openScreen(page, "appearance");
  const results = await page.evaluate(() => {
    const context = document.createElement("canvas").getContext("2d", { willReadFrequently: true })!;
    const rgb = (color: string) => {
      context.fillStyle = color;
      context.fillRect(0, 0, 1, 1);
      return [...context.getImageData(0, 0, 1, 1).data.slice(0, 3)];
    };
    const luminance = (color: string) => {
      const [r, g, b] = rgb(color).map(value => value / 255).map(value => value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4);
      return r * 0.2126 + g * 0.7152 + b * 0.0722;
    };
    const contrast = (one: string, other: string) => {
      const [dark, light] = [luminance(one), luminance(other)].sort((left, right) => left - right);
      return (light + 0.05) / (dark + 0.05);
    };
    const root = document.documentElement;
    const token = (name: string) => {
      const probe = document.body.appendChild(document.createElement("i"));
      probe.style.color = `var(${name})`;
      const { color } = getComputedStyle(probe);
      probe.remove();
      return color;
    };
    // The last two are just below and above the lightness where the text turns dark.
    const brands = ["#facc15", "#f97316", "#48a2b9", "#49a3ba"];
    for (let hue = 0; hue < 360; hue += 30) for (let lightness = 10; lightness <= 95; lightness += 5) brands.push(`hsl(${hue} 100% ${lightness}%)`);
    return brands.map(brand => {
      root.style.setProperty("--studio-brand", brand);
      const fill = token("--studio-action-primary-bg");
      const text = token("--studio-action-primary-fg");
      return {
        brand,
        kept: Math.max(...rgb(fill).map((value, index) => Math.abs(value - rgb(brand)[index]))) <= 1,
        text: Math.min(contrast(fill, text), contrast(token("--studio-action-primary-bg-hover"), text)),
        mark: contrast(token("--studio-action-primary-mark"), token("--studio-surface"))
      };
    });
  });
  expect(results.slice(0, 2).map(result => result.kept)).toEqual([true, true]);
  expect(results.filter(result => result.text < 4.5)).toEqual([]);
  expect(results.filter(result => result.mark < 3)).toEqual([]);
});

for (const theme of ["rose", "orange", "yellow", "green", "violet", "graphite"]) for (const mode of ["light", "dark"] as const) {
  test(`the ${theme} theme keeps ${mode} readable`, async ({ page }) => {
    await useMode(page, mode);
    await page.addInitScript(id => localStorage.setItem("elsa-studio-theme", id), theme);
    for (const screen of ["appearance", "templates"]) {
      await openScreen(page, screen);
      await expect(page.locator("html")).toHaveAttribute("data-studio-theme", new RegExp(`${theme}$`));
      if (screen === "appearance") await assertPrimaryButtonStates(page);
      expect(await contrastViolations(page)).toEqual([]);
    }
  });
}

test("a host's theme can be picked, with its own colors", async ({ page }) => {
  await useMode(page, "light");
  await page.route("**/northstar.css", route => route.fulfill({
    contentType: "text/css",
    body: '[data-studio-theme~="northstar"] { --studio-bg: rgb(240, 250, 255); --studio-nav-active: rgb(83, 48, 105); }'
  }));
  await page.addInitScript(() => {
    window.__ELSA_STUDIO_RUNTIME__ = {
      branding: { accentColor: "#0f766e" },
      appearance: { themes: [{ id: "northstar", name: "Northstar", baseTheme: "rose", accentColor: "#facc15", stylesheetUrl: "/northstar.css" }] }
    };
  });
  await openScreen(page, "appearance");
  await page.getByRole("radio", { name: /^Northstar/ }).check();
  await expect(page.locator("body")).toHaveCSS("background-color", "rgb(240, 250, 255)");
  await expect(page.locator("html")).toHaveCSS("--studio-brand", "#facc15");
  await expect(page.locator("html")).toHaveCSS("--studio-nav-active", "rgb(83, 48, 105)");
});

test("a chosen mode applies at once and survives a reload", async ({ page }) => {
  await openScreen(page, "appearance");
  await page.getByRole("radio", { name: /^Dark/ }).check();
  await expect(page.locator("html")).toHaveAttribute("data-theme-appearance", "dark");
  await page.reload();
  await expect(page.getByRole("radio", { name: /^Dark/ })).toBeChecked();
  await expect(page.locator("html")).toHaveAttribute("data-theme-appearance", "dark");
});

test("an OS mode change keeps the selected activity and its unsaved property", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 960 });
  await page.goto("/studio-shell.html?composition=sequence");
  await page.getByRole("button", { name: "1. Notify buyer", exact: true }).click();
  await inspectorTab(page, "Settings").click();
  const name = page.getByRole("textbox", { name: /^Display name/ });
  await name.fill("Unsaved customer message");
  await page.emulateMedia({ colorScheme: "dark" });
  await expect(page.locator("html")).toHaveAttribute("data-theme-appearance", "dark");
  await expect(name).toHaveValue("Unsaved customer message");
  await expect(page.getByRole("button", { name: "1. Unsaved customer message", exact: true })).toHaveAttribute("aria-pressed", "true");
});

for (const mode of modes) test(`confirmations fill the button with the color of the action (${mode})`, async ({ page }) => {
  await useMode(page, mode);
  await page.goto("/studio-shell.html?screen=dialogs");
  await expect(page.locator("html")).toHaveAttribute("data-theme-appearance", mode);
  for (const [action, token, hoverToken] of [
    ["Delete workflow", "--studio-danger", null],
    ["Publish workflow", "--studio-action-primary-bg", "--studio-action-primary-bg-hover"]
  ] as const) {
    await page.getByRole("button", { name: action, exact: true }).click();
    const confirm = page.getByRole("dialog").getByRole("button", { name: "Confirm", exact: true });
    const expected = await resolveTokenColor(confirm, token);
    await expect(confirm).toHaveCSS("background-color", expected);
    if (hoverToken) {
      const expectedHover = await resolveTokenColor(confirm, hoverToken);
      await confirm.hover();
      await expect(confirm).toHaveCSS("background-color", expectedHover);
      expect(await contrastViolations(page)).toEqual([]);
    }
    await page.getByRole("dialog").getByRole("button", { name: "Cancel", exact: true }).click();
  }
});

test("high contrast draws node borders and keyboard focus in the graph", async ({ page }) => {
  await useMode(page, "high-contrast");
  await page.setViewportSize({ width: 1440, height: 960 });
  await page.goto("/studio-shell.html?composition=flowchart");
  const graphNode = page.locator(".react-flow__node").first();
  await expect(graphNode).toBeVisible();
  await page.keyboard.press("Tab");
  await graphNode.focus();
  const node = graphNode.locator(".wf-node");
  await expect(node).not.toHaveCSS("border-top-color", "rgba(0, 0, 0, 0)");
  await expect(node).toHaveCSS("outline-style", "solid");
  await expect(node).toHaveCSS("outline-width", "2px");
  const collapse = page.getByRole("button", { name: "Collapse inspector panel", exact: true });
  await collapse.focus();
  await expect(collapse).toHaveCSS("outline-style", "solid");
  await expect(collapse).toHaveCSS("outline-width", "2px");
});

test("the workflow editor docks its steps beside the inspector and fits a phone", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 960 });
  await page.goto("/studio-shell.html?composition=sequence");
  const step = page.getByRole("button", { name: "1. Notify buyer", exact: true });
  await step.click();
  const stepBounds = (await step.boundingBox())!;
  const inspector = (await page.getByRole("complementary", { name: "Inspector", exact: true }).boundingBox())!;
  expect(stepBounds.x + stepBounds.width).toBeLessThanOrEqual(inspector.x + 1);
  await page.setViewportSize({ width: 390, height: 960 });
  await expect(page.getByRole("list", { name: "Sequence steps" })).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1)).toBe(true);
});

test("live logs keep their pause, details and empty state", async ({ page }) => {
  await openScreen(page, "logs");
  const pause = page.getByRole("button", { name: "Pause", exact: true });
  await pause.click();
  await expect(pause).toHaveAttribute("aria-pressed", "true");
  await pause.click();
  await page.getByRole("button", { name: "Close structured log details", exact: true }).click();
  await page.getByRole("searchbox", { name: "Filter by category", exact: true }).fill("empty");
  await expect(page.getByRole("row", { name: /Select Information structured log/ })).toHaveCount(0);
  await expect(page.getByText("No logs match these filters.", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Reset filters", exact: true })).toBeVisible();
});

test("a public UI consumer gets the same look without host CSS", async ({ page }) => {
  await page.route("**/samples/weather-forecast", route => route.fulfill({ json: [{ date: "2026-10-31", summary: "Sunny", temperatureC: 20, temperatureF: 68 }] }));
  await page.goto("/module-ui.html");
  await expect(page.locator(".studio-page-header").first().getByRole("heading")).toHaveCSS("font-size", "20px");
  const row = page.getByRole("region", { name: "Selectable public collection", exact: true }).getByRole("row").nth(1);
  await expect(row).toHaveCSS("min-height", "36px");
  await row.focus();
  await row.press("Enter");
  await expect(row).toHaveAttribute("aria-selected", "true");
});
