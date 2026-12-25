import { expect, test } from "@playwright/test";
import { isFieldUnobscured } from "../visibleContent";

for (const appearance of ["light", "dark"]) for (const height of [600, 844]) for (const state of ["hint", "error"]) {
  test(`keeps supporting ${state} text readable above persistent notices (${appearance}, ${height}px)`, async ({ page }, info) => {
    await page.setViewportSize({ width: 390, height });
    await page.goto(`/settings/feature-management?mode=settings&appearance=${appearance}&focus-notices&supporting-text=${state}`);
    await page.evaluate(() => document.fonts.ready);
    const field = page.getByRole("textbox", { name: "Setting 12", exact: true });
    await field.fill("Retained supporting-text value");
    await field.evaluate(element => (element as HTMLInputElement).setSelectionRange(3, 9));
    for (let notice = 0; notice < 3; notice++) {
      await page.getByRole("button", { name: "Show focus notice", exact: true }).click();
      await expect(page.locator(".studio-toast")).toHaveCount(notice + 1);
      await expect.poll(() => field.evaluate(isFieldUnobscured)).toBe(true);
    }
    const helper = page.locator(".studio-field-hint, .studio-field-error");
    await expect(helper).toHaveText(state === "error" ? "This name is already in use. Choose a different name before saving."
      : "Use a readable name. Supporting instructions remain available while editing this field.");
    await page.screenshot({ path: info.outputPath("supporting-text-above-notices.png") });
    await info.attach("supporting-text.aria.yml", { body: await page.locator("body").ariaSnapshot(), contentType: "text/yaml" });

    // Refute the visibility oracle with an overlay over only the supporting message.
    const bounds = (await helper.boundingBox())!;
    await page.evaluate(box => {
      const overlay = document.createElement("div"); overlay.id = "supporting-text-overlay";
      Object.assign(overlay.style, { position: "fixed", left: `${box.x}px`, top: `${box.y}px`, width: `${box.width}px`, height: `${box.height}px`, zIndex: "99999", background: "black" });
      document.body.append(overlay);
    }, bounds);
    expect(await field.evaluate(isFieldUnobscured)).toBe(false);
    await page.locator("#supporting-text-overlay").evaluate(element => element.remove());
    await expect.poll(() => field.evaluate(isFieldUnobscured)).toBe(true);

    await page.getByRole("button", { name: state === "error" ? "Show supporting instructions" : "Show field validation", exact: true }).click();
    await expect(helper).toHaveClass(state === "error" ? "studio-field-hint" : "studio-field-error");
    await expect.poll(() => field.evaluate(isFieldUnobscured)).toBe(true);
    await page.setViewportSize({ width: 390, height: height === 600 ? 844 : 600 });
    await expect.poll(() => field.evaluate(isFieldUnobscured)).toBe(true);
    await expect(field).toBeFocused();
    await expect(field).toHaveValue("Retained supporting-text value");
    expect(await field.evaluate(element => [(element as HTMLInputElement).selectionStart, (element as HTMLInputElement).selectionEnd])).toEqual([3, 9]);
    while (await page.locator(".studio-toast").count()) await page.getByRole("button", { name: "Dismiss notification", exact: true }).first().click();
    await expect.poll(() => page.locator(".content").evaluate(element => (element as HTMLElement).style.paddingBlockEnd)).toBe("");
    await field.focus();
    await expect.poll(() => field.evaluate(isFieldUnobscured)).toBe(true);
  });
}

for (const appearance of ["light", "dark"]) for (const height of [600, 844]) {
  test(`keeps the last Settings field clear of wrapped persistent toasts (${appearance}, ${height}px)`, async ({ page }, info) => {
    await page.setViewportSize({ width: 390, height });
    await page.goto(`/settings/feature-management?mode=settings&appearance=${appearance}&focus-notices`);
    await page.evaluate(() => document.fonts.ready);
    const field = page.getByRole("textbox", { name: "Setting 12", exact: true });
    await field.fill("Retained phone value");
    await field.evaluate(element => (element as HTMLInputElement).setSelectionRange(3, 9));
    for (let notice = 0; notice < 3; notice++) {
      await page.getByRole("button", { name: "Show focus notice", exact: true }).click();
      await expect(page.locator(".studio-toast")).toHaveCount(notice + 1);
      await expect(field).toBeFocused();
      await expect.poll(() => field.evaluate(isFieldUnobscured)).toBe(true);
    }
    await expect(field).toHaveValue("Retained phone value");
    expect(await field.evaluate(element => [(element as HTMLInputElement).selectionStart, (element as HTMLInputElement).selectionEnd])).toEqual([3, 9]);
    await page.screenshot({ path: info.outputPath("focused-field-above-notices.png") });
    await page.setViewportSize({ width: 390, height: height === 600 ? 844 : 600 });
    await expect.poll(() => field.evaluate(isFieldUnobscured)).toBe(true);
    await expect(field).toBeFocused();

    const dismiss = page.getByRole("button", { name: "Dismiss notification", exact: true }).first();
    await dismiss.focus();
    await expect(dismiss).toBeFocused();
    await expect.poll(() => page.locator(".content").evaluate(element => (element as HTMLElement).style.paddingBlockEnd)).toBe("");
    await dismiss.press("Enter");
    await expect(page.locator(".studio-toast")).toHaveCount(2);
    await expect(page.locator(".studio-toast").first()).toBeFocused();
    while (await page.locator(".studio-toast").count()) {
      await page.getByRole("button", { name: "Dismiss notification", exact: true }).first().click();
    }
    await field.focus();
    await expect.poll(() => field.evaluate(isFieldUnobscured)).toBe(true);
    await expect(field).toHaveValue("Retained phone value");
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
  });
}

for (const appearance of ["light", "dark"]) for (const bound of ["start", "end"]) {
  test(`reveals the full field through an outer clip at the inner scrollport's ${bound} bound (${appearance})`, async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 600 });
    await page.goto(`/settings/feature-management?mode=settings&appearance=${appearance}&focus-notices&nested-focus`);
    await page.evaluate(() => document.fonts.ready);
    const field = page.getByRole("textbox", { name: bound === "start" ? "Setting 1" : "Setting 12", exact: true });
    await field.fill("Nested retained value");
    await expect.poll(() => field.evaluate(isFieldUnobscured)).toBe(true);
    // The last fixture field has trailing space inside its frame, so end clipping exceeds the border's one pixel.
    // Reproduce a native input already visible while its legend/frame is clipped by the outer port.
    const clipped = await field.evaluate((element, edge) => {
      const input = element as HTMLInputElement;
      const inner = input.closest<HTMLElement>("[data-nested-focus-port]")!;
      const outer = input.closest<HTMLElement>(".content")!;
      inner.scrollTop = edge === "start" ? 0 : inner.scrollHeight - inner.clientHeight;
      const clip = outer.getBoundingClientRect();
      const target = input.getBoundingClientRect();
      outer.scrollTop += edge === "start" ? target.top - (clip.top + outer.clientTop + 1)
        : target.bottom - (clip.top + outer.clientTop + outer.clientHeight - 1);
      const native = input.getBoundingClientRect();
      const frame = input.closest<HTMLElement>(".studio-form-control")!.getBoundingClientRect();
      const top = clip.top + outer.clientTop, bottom = top + outer.clientHeight;
      return { nativeVisible: native.top >= top && native.bottom <= bottom,
        frameClipped: frame.top < top - 1 || frame.bottom > bottom + 1,
        innerAtBound: Math.abs(inner.scrollTop - (edge === "start" ? 0 : inner.scrollHeight - inner.clientHeight)) <= 1 };
    }, bound);
    expect(clipped).toEqual({ nativeVisible: true, frameClipped: true, innerAtBound: true });
    await page.evaluate(() => window.dispatchEvent(new Event("resize")));
    await expect.poll(() => field.evaluate(isFieldUnobscured)).toBe(true);
    await expect(field).toBeFocused();
    await expect(field).toHaveValue("Nested retained value");
    await page.getByRole("button", { name: "Show focus notice", exact: true }).click();
    await expect.poll(() => field.evaluate(isFieldUnobscured)).toBe(true);
    await expect(field).toBeFocused();
    await expect(field).toHaveValue("Nested retained value");
  });
}

for (const appearance of ["light", "dark"]) {
  test(`reveals a large composite field's active input and label through the inner clip (${appearance})`, async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 600 });
    await page.goto(`/settings/feature-management?mode=settings&appearance=${appearance}&focus-notices&nested-focus&large-frame`);
    await page.evaluate(() => document.fonts.ready);
    const field = page.getByRole("textbox", { name: "Setting 1", exact: true });
    await field.fill("Large composite retained value");
    await expect.poll(() => field.evaluate(isFieldUnobscured, false)).toBe(true);
    const clipped = await field.evaluate(element => {
      const input = element as HTMLInputElement;
      const inner = input.closest<HTMLElement>("[data-nested-focus-port]")!;
      const label = input.labels![0];
      const top = inner.getBoundingClientRect().top + inner.clientTop;
      inner.scrollTop += label.getBoundingClientRect().top - top + 4;
      const control = input.getBoundingClientRect();
      return { nativeVisible: control.top >= top && control.bottom <= top + inner.clientHeight,
        labelClipped: label.getBoundingClientRect().top < top,
        frameTooTall: input.closest<HTMLElement>(".studio-form-control")!.getBoundingClientRect().height > inner.clientHeight };
    });
    expect(clipped).toEqual({ nativeVisible: true, labelClipped: true, frameTooTall: true });
    await page.evaluate(() => window.dispatchEvent(new Event("resize")));
    await expect.poll(() => field.evaluate(isFieldUnobscured, false)).toBe(true);
    await expect(field).toBeFocused();
    await expect(field).toHaveValue("Large composite retained value");
    await page.getByRole("button", { name: "Show focus notice", exact: true }).click();
    await expect.poll(() => field.evaluate(isFieldUnobscured, false)).toBe(true);
    await expect(field).toBeFocused();
    await expect(field).toHaveValue("Large composite retained value");
    const dismiss = page.getByRole("button", { name: "Dismiss notification", exact: true });
    await dismiss.focus();
    await expect(dismiss).toBeInViewport();
    await expect(dismiss).toBeFocused();
    await dismiss.press("Enter");
    await expect(page.locator(".studio-toast")).toHaveCount(0);
  });
}


for (const appearance of ["light", "dark"]) {
  test(`keeps a dock-reduced scrollport stable across repeated toast reveals and shrink (${appearance})`, async ({ page }, info) => {
    await page.setViewportSize({ width: 390, height: 600 });
    await page.addInitScript(() => {
      localStorage.setItem("elsa-studio-bottom-panel-collapsed", "false");
      localStorage.setItem("elsa-studio-bottom-panel-height", "260");
    });
    await page.goto(`/settings/feature-management?mode=settings&appearance=${appearance}&focus-notices&short-focus`);
    await page.evaluate(() => document.fonts.ready);
    const port = page.locator(".content");
    const link = page.getByRole("link", { name: "Inline Settings link", exact: true });
    const resize = page.getByRole("separator", { name: "Resize bottom panel", exact: true });
    const setNaturalHeight = async (height: number) => {
      const current = await port.evaluate(element => element.clientHeight);
      const handle = (await resize.boundingBox())!;
      await page.mouse.move(handle.x + 2, handle.y + handle.height / 2);
      await page.mouse.down();
      await page.mouse.move(handle.x + 2, handle.y + handle.height / 2 - (current - height));
      await page.mouse.up();
      await expect.poll(() => port.evaluate(element => element.clientHeight)).toBe(height);
    };
    await setNaturalHeight(150);
    await link.focus();
    for (let notice = 0; notice < 3; notice++) await page.getByRole("button", { name: "Show focus notice", exact: true }).click();
    await expect(page.locator(".studio-toast")).toHaveCount(3);
    const assertStable = async (naturalHeight: number) => {
      await expect.poll(() => link.evaluate(isFieldUnobscured)).toBe(true);
      for (let repeat = 0; repeat < 6; repeat++) {
        await page.evaluate(async () => {
          window.dispatchEvent(new Event("resize"));
          for (let frame = 0; frame < 3; frame++) await new Promise<void>(resolve => requestAnimationFrame(() => resolve()));
        });
        const geometry = await port.evaluate(element => {
          const node = element as HTMLElement, style = getComputedStyle(node);
          return { height: node.clientHeight, padding: parseFloat(style.paddingBlockStart) + parseFloat(style.paddingBlockEnd), reserved: node.style.paddingBlockEnd !== "" };
        });
        expect(geometry.height).toBe(naturalHeight);
        expect(geometry.padding).toBeLessThanOrEqual(naturalHeight);
        expect(geometry.reserved).toBe(true);
        await expect(link).toBeFocused();
        expect(await link.evaluate(isFieldUnobscured)).toBe(true);
        await expect(page.locator(".studio-toast")).toHaveCount(3);
      }
    };
    await assertStable(150);
    // A bare link is its own frame: prove the shared predicate detects a real external overlay.
    await link.evaluate(element => {
      const bounds = element.getBoundingClientRect();
      const overlay = element.ownerDocument.createElement("div");
      overlay.setAttribute("data-focus-occlusion-control", "");
      overlay.setAttribute("aria-hidden", "true");
      Object.assign(overlay.style, { position: "fixed", zIndex: "2147483647", background: "Canvas",
        left: `${bounds.left}px`, top: `${bounds.top}px`, width: `${bounds.width}px`, height: `${bounds.height}px` });
      element.ownerDocument.body.append(overlay);
    });
    try {
      await expect.poll(() => link.evaluate(isFieldUnobscured)).toBe(false);
      await expect(link).toBeFocused();
    } finally {
      await page.locator("[data-focus-occlusion-control]").evaluate(element => element.remove());
    }
    await expect.poll(() => link.evaluate(isFieldUnobscured)).toBe(true);
    // Dragging the real dock does not steal focus from the inline control.
    await setNaturalHeight(120);
    await assertStable(120);
    await page.screenshot({ path: info.outputPath("short-workspace-stable-clearance.png") });
    const dismiss = page.getByRole("button", { name: "Dismiss notification", exact: true }).first();
    await dismiss.focus();
    await expect.poll(() => port.evaluate(element => (element as HTMLElement).style.paddingBlockEnd)).toBe("");
    await dismiss.press("Enter");
    await expect(page.locator(".studio-toast")).toHaveCount(2);
  });
}

for (const [width, height] of [[390, 844], [1440, 900]]) {
  test(`keeps the save bar in place, and it and the fields clear of notices and each other (${width}px)`, async ({ page }, info) => {
    await page.setViewportSize({ width, height });
    await page.goto("/settings/feature-management?mode=settings&appearance=light&focus-notices&save-bar");
    await page.evaluate(() => document.fonts.ready);
    const save = page.getByRole("button", { name: "Save", exact: true });
    const barTop = async () => (await page.locator(".studio-save-bar").boundingBox())!.y;
    const top = await barTop();
    // The page took the focus when it opened, without scrolling the space above its title away.
    await expect(page.locator(".studio-detail-page")).toBeFocused();
    expect(await page.locator(".content").evaluate(element => element.scrollTop)).toBe(0);

    const last = page.getByRole("textbox", { name: "Setting 12", exact: true });
    const tabThroughFields = async () => {
      await page.getByRole("textbox", { name: "Setting 1", exact: true }).focus();
      for (let setting = 2; setting <= 12; setting++) {
        await page.keyboard.press("Tab");
        const field = page.getByRole("textbox", { name: `Setting ${setting}`, exact: true });
        await expect(field).toBeFocused();
        await expect.poll(() => field.evaluate(isFieldUnobscured)).toBe(true);
      }
    };
    await tabThroughFields();

    await page.getByRole("button", { name: "Show focus notice", exact: true }).dispatchEvent("click");
    await expect(page.locator(".studio-toast")).toHaveCount(1);
    await expect.poll(() => last.evaluate(isFieldUnobscured)).toBe(true);
    await expect.poll(() => save.evaluate(isFieldUnobscured)).toBe(true);
    await save.focus();
    await expect.poll(barTop).toBe(top);
    expect(await save.evaluate(isFieldUnobscured)).toBe(true);
    await page.screenshot({ path: info.outputPath("save-bar-below-notice.png") });

    // The error of a failed save makes the bar taller.
    await save.click();
    const error = page.locator(".studio-save-bar").getByRole("alert");
    await expect(error).toContainText("could not be saved");
    await expect.poll(() => error.evaluate(isFieldUnobscured)).toBe(true);
    await tabThroughFields();
    await expect.poll(() => error.evaluate(isFieldUnobscured)).toBe(true);
    await page.screenshot({ path: info.outputPath("save-error-below-notice.png") });
  });
}

for (const [width, height] of [[390, 480], [1440, 360]]) {
  test(`keeps notices still in a short window with reduced motion (${width}x${height}px)`, async ({ page }) => {
    await page.emulateMedia({ reducedMotion: "reduce" });
    await page.setViewportSize({ width, height });
    await page.goto("/settings/feature-management?mode=settings&appearance=light&focus-notices&save-bar");
    for (let notice = 1; notice <= 3; notice++) {
      await page.getByRole("button", { name: "Show focus notice", exact: true }).dispatchEvent("click");
      await expect(page.locator(".studio-toast")).toHaveCount(notice);
    }
    await page.getByRole("textbox", { name: "Setting 6", exact: true }).focus();
    await expect.poll(() => page.locator(".studio-toast-host").evaluate(async host => {
      const tops = new Set<number>();
      for (let frame = 0; frame < 12; frame++) {
        await new Promise(requestAnimationFrame);
        tops.add(host.getBoundingClientRect().top);
      }
      return tops.size;
    })).toBe(1);
  });
}
