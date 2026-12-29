import { expect, test } from "@playwright/test";
import { openExecutionInputs } from "./executionDetails";

for (const host of ["editor", "instance"]) {
  for (const theme of ["light", "dark"]) {
    test(`pulses a newly confirmed activity in the ${host} (${theme})`, async ({ page }, testInfo) => {
      await page.setViewportSize({ width: 1440, height: 1000 });
      await page.goto(`/?mode=activity-duplicate-editor&host=${host}&run-canvas=unique&execution-motion=1&theme=${theme}`);
      const canvas = host === "instance" ? page.getByRole("region", { name: "Workflow run canvas", exact: true }) : page.getByLabel("Workflow canvas", { exact: true });
      if (host === "editor") {
        await page.getByRole("button", { name: "Test run", exact: true }).click();
        await page.getByRole("button", { name: "Start Test Run", exact: true }).click();
      }
      const source = canvas.getByRole("button", { name: /^Notify buyer\. Node ID:/ });
      await expect(source).toHaveAccessibleName(/Run state: Completed/);
      await source.click();
      await openExecutionInputs(page);
      await expect(page.getByText("Current: 1", { exact: true })).toBeVisible();
      const pulse = canvas.locator(".wf-execution-node-pulse");
      await expect(pulse).toHaveCount(0);
      const location = page.url();
      await page.getByRole("button", { name: "Complete fixture execution", exact: true }).click();
      await expect(pulse.first()).toBeAttached();
      await expect(pulse.first()).not.toHaveCSS("display", "none");
      await expect(pulse.first()).toHaveCSS("animation-name", "wf-recorded-activity");
      await expect(pulse.first()).toHaveAttribute("aria-hidden", "true");
      await page.screenshot({ path: testInfo.outputPath(`${host}-${theme}-confirmed-pulse.png`), fullPage: true });
      await expect(source).toHaveAccessibleName(/Selected/);
      expect(page.url()).toBe(location);
      await expect(pulse).toHaveCount(0);
    });
  }

  test(`honors reduced motion while retaining execution status in the ${host}`, async ({ page }) => {
    await page.emulateMedia({ reducedMotion: "reduce" });
    await page.goto(`/?mode=activity-duplicate-editor&host=${host}&run-canvas=unique&execution-motion=1`);
    const canvas = host === "instance" ? page.getByRole("region", { name: "Workflow run canvas", exact: true }) : page.getByLabel("Workflow canvas", { exact: true });
    if (host === "editor") {
      await page.getByRole("button", { name: "Test run", exact: true }).click();
      await page.getByRole("button", { name: "Start Test Run", exact: true }).click();
    }
    await expect(canvas.getByRole("button", { name: /^Notify buyer\. Node ID:/ })).toHaveAccessibleName(/Run state: Completed/);
    await page.getByRole("button", { name: "Complete fixture execution", exact: true }).click();
    const pulse = canvas.locator(".wf-execution-node-pulse").first();
    await expect(pulse).toHaveCSS("animation-name", "none");
    await expect(pulse).toHaveCSS("display", "none");
    await expect(canvas.getByRole("button", { name: /^Write Line\. Node ID: write-two/ })).toHaveAccessibleName(/Run state: Completed/);
  });
}

for (const host of ["editor", "instance"]) for (const reduced of [false, true]) {
  test(`shows a confirmed Sequence batch in the ${host}, reduced motion ${reduced}`, async ({ page }, testInfo) => {
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.emulateMedia({ reducedMotion: reduced ? "reduce" : "no-preference" });
    await page.goto(`/?mode=activity-duplicate-editor&host=${host}&run-canvas=unique&composition=sequence&execution-motion=1`);
    const canvas = host === "instance" ? page.getByRole("region", { name: "Workflow run canvas", exact: true }) : page.getByLabel("Sequence canvas", { exact: true });
    if (host === "editor") {
      await page.getByRole("button", { name: "Test run", exact: true }).click();
      await page.getByRole("button", { name: "Start Test Run", exact: true }).click();
    }
    const source = canvas.getByRole("button", { name: "1. Notify buyer", exact: true });
    await expect(source.locator("..")).toContainText("Completed");
    await source.click();
    await openExecutionInputs(page);
    await expect(page.getByText("Current: 1", { exact: true })).toBeVisible();
    const pulses = canvas.locator(".wf-execution-node-pulse");
    await expect(pulses).toHaveCount(0);
    await page.getByRole("button", { name: "Complete fixture execution", exact: true }).click();
    await expect(pulses).toHaveCount(2);
    await expect(pulses.first()).toHaveCSS("animation-name", reduced ? "none" : "wf-recorded-activity");
    if (reduced) await expect(pulses.first()).toHaveCSS("display", "none");
    await expect(source).toHaveAttribute("aria-pressed", "true");
    await page.screenshot({ path: testInfo.outputPath(`${host}-sequence-${reduced ? "reduced" : "animated"}.png`), fullPage: true });
    await expect(pulses).toHaveCount(0);
  });
}

for (const host of ["editor", "instance"]) {
  test(`baselines fresh evidence after a disconnected interval in the ${host}`, async ({ page }) => {
    await page.goto(`/?mode=activity-duplicate-editor&host=${host}&run-canvas=unique&execution-motion=1`);
    const canvas = host === "instance" ? page.getByRole("region", { name: "Workflow run canvas", exact: true }) : page.getByLabel("Workflow canvas", { exact: true });
    if (host === "editor") {
      await page.getByRole("button", { name: "Test run", exact: true }).click();
      await page.getByRole("button", { name: "Start Test Run", exact: true }).click();
    }
    const source = canvas.getByRole("button", { name: /^Notify buyer\. Node ID:/ });
    await expect(source).toHaveAccessibleName(/Run state: Completed/); await source.click();
    await openExecutionInputs(page);
    await expect(page.getByText("Current: 1", { exact: true })).toBeVisible();
    await page.evaluate(() => {
      const state = window as Window & { recoveredPulses?: number };
      state.recoveredPulses = 0;
      new MutationObserver(changes => {
        for (const change of changes) for (const node of change.addedNodes) if (node instanceof Element)
          state.recoveredPulses! += Number(node.matches(".wf-execution-node-pulse")) + node.querySelectorAll(".wf-execution-node-pulse").length;
      }).observe(document.body, { childList: true, subtree: true });
    });
    await page.getByRole("button", { name: "Disconnect fixture reads", exact: true }).click();
    if (host === "editor") await expect(page.getByText(/Execution observation disconnected|Fixture connection dropped/).first()).toBeVisible();
    // The run instance workbench no longer shows a live observation notice (#4903); wait for a dropped read instead.
    else await expect.poll(() => page.evaluate(() => (window as Window & { droppedFixtureReads?: number }).droppedFixtureReads ?? 0)).toBeGreaterThan(0);
    await page.getByRole("button", { name: "Complete fixture execution", exact: true }).click();
    await page.getByRole("button", { name: "Reconnect fixture reads", exact: true }).click();
    await expect(canvas.getByRole("button", { name: /^Write Line\. Node ID: write-two/ })).toHaveAccessibleName(/Run state: Completed/);
    expect(await page.evaluate(() => (window as Window & { recoveredPulses?: number }).recoveredPulses)).toBe(0);
    await expect(source).toHaveAccessibleName(/Selected/);
  });
}

for (const theme of ["light", "dark"]) {
  test(`shows the first confirmed batch of a fast completed local Test Run (${theme})`, async ({ page }) => {
    await page.goto(`/?mode=activity-duplicate-editor&run-canvas=unique&theme=${theme}`);
    await page.getByRole("button", { name: "Test run", exact: true }).click();
    await page.getByRole("button", { name: "Start Test Run", exact: true }).click();
    await expect(page.getByLabel("Workflow canvas", { exact: true }).locator(".wf-execution-node-pulse")).toHaveCount(2);
    await expect(page.getByRole("region", { name: "Test run summary", exact: true }).getByText("Completed", { exact: true })).toBeVisible();
  });
}
