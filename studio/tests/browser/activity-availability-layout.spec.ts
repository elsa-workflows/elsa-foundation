import { expect, test, type Page } from "@playwright/test";

async function open(page: Page, mode: string, width: number, height: number, parameters = "") {
  await page.setViewportSize({ width, height });
  await page.addInitScript(mode => localStorage.setItem("elsa-studio-theme-mode", mode), mode);
  await page.goto(`/studio-shell.html?screen=availability&bottom-panel${parameters}`);
  await expect(page.getByRole("heading", { name: "Activity availability", exact: true })).toBeVisible();
}

for (const mode of ["light", "dark"]) {
  for (const short of [false, true]) {
    test(`fills available height with a ${short ? "short" : "long"} availability list in ${mode}`, async ({ page }) => {
      await open(page, mode, 1440, 1080, short ? "&short" : "");
      const list = page.locator(".availability-activity-list");
      const initial = (await list.boundingBox())!;
      expect(initial.height).toBeGreaterThan(520);
      const content = (await page.locator(".content").boundingBox())!;
      expect(content.y + content.height - initial.y - initial.height).toBeLessThan(70);
      await page.setViewportSize({ width: 1440, height: 1320 });
      await expect.poll(async () => (await list.boundingBox())!.height).toBeGreaterThan(initial.height + 200);

      await page.getByRole("button", { name: "Expand bottom panel", exact: true }).click();
      const expanded = (await list.boundingBox())!;
      expect(expanded.height).toBeLessThan(initial.height + 100);
      expect(expanded.y + expanded.height).toBeLessThan((await page.locator(".bottom-panel").boundingBox())!.y);
      await expect(page.getByRole("switch", { name: "Fixture activity 001 available in new workflows", exact: true })).toBeDisabled();

      const filter = page.getByPlaceholder("Filter activities…");
      await filter.fill("Fixture activity 002");
      await page.getByRole("button", { name: /Fixture activity 002/ }).click();
      const details = page.getByRole("complementary", { name: "Fixture activity 002 details" });
      expect((await details.boundingBox())!.height).toBeCloseTo((await list.boundingBox())!.height, 0);
      const detailsBody = details.locator(".availability-details-body");
      await expect.poll(() => detailsBody.evaluate(element => element.scrollHeight - element.clientHeight)).toBeGreaterThan(0);
      await details.getByRole("button", { name: "Close details", exact: true }).click();
      await filter.fill("No matching activity");
      await expect(list.getByText("No activities match the filter.", { exact: true })).toBeVisible();
      expect((await list.boundingBox())!.height).toBeCloseTo(expanded.height, 0);
      await filter.fill("");

      if (!short) {
        const box = (await list.boundingBox())!;
        await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
        await page.mouse.wheel(0, 10000);
        await expect(page.getByRole("switch", { name: "Fixture activity 096 available in new workflows", exact: true })).toBeInViewport();
      }
      expect(await page.evaluate(() => window.scrollY)).toBe(0);
      expect(await page.locator(".content").evaluate(element => element.scrollTop)).toBe(0);
    });
  }
}

for (const width of [1280, 390]) {
  test(`keeps availability controls and details reachable in a short ${width}px workspace`, async ({ page }) => {
    await open(page, "dark", width, 640, "&extras");
    await page.getByRole("button", { name: "Expand bottom panel", exact: true }).click();
    const list = page.locator(".availability-activity-list");
    await list.getByRole("button", { name: /Fixture activity 002/ }).click();
    const details = page.getByRole("complementary", { name: "Fixture activity 002 details" });
    await details.getByRole("button", { name: "Close details", exact: true }).click();
    const unresolved = page.getByText("Unknown set", { exact: true });
    await unresolved.scrollIntoViewIfNeeded();
    await expect(unresolved).toBeInViewport();
    expect((await unresolved.boundingBox())!.y).toBeLessThan((await page.locator(".bottom-panel").boundingBox())!.y);
    const mode = page.getByRole("button", { name: /^All except/ });
    await mode.focus();
    await expect(mode).toBeInViewport();
    expect(await page.evaluate(() => window.scrollY)).toBe(0);
  });
}

// A row says why an activity is unavailable however narrow its list, and the page never scrolls sideways (#6407).
const blocked = [
  ["Wait For Approval", "This activity waits before it finishes, which this host does not run for installed activities yet."],
  ["Send Approval Reminder Email", "This activity takes child activities (a structure input), which this host does not run for installed activities yet."]
] as const;

async function expectWholeRows(page: Page) {
  const list = (await page.locator(".availability-activity-list").boundingBox())!;
  for (const [name, reason] of blocked) {
    const row = page.locator(".availability-activity-row").filter({ hasText: name });
    await expect(row.locator(".availability-activity-description")).toHaveText(reason);
    for (const part of [row.locator(".availability-activity-title-line strong"), row.locator(".availability-activity-title-line code"), row.locator(".availability-activity-description")]) {
      const clipped = await part.evaluate(element => ({ x: element.scrollWidth - element.clientWidth, y: element.scrollHeight - element.clientHeight }));
      expect(clipped, `${name}: shown whole, not clipped or cut short`).toEqual({ x: 0, y: 0 });
    }
    const toggle = (await row.getByRole("switch").boundingBox())!;
    expect(toggle.width, `${name}: the switch keeps its size`).toBeGreaterThan(24);
    expect(toggle.x + toggle.width, `${name}: the switch stays inside the list`).toBeLessThanOrEqual(list.x + list.width);
    // In a list this narrow the row stacks: the name and reason take its width, the state and switch go below them.
    const reasonBox = (await row.locator(".availability-activity-description").boundingBox())!;
    expect(toggle.y, `${name}: the switch sits below the reason`).toBeGreaterThanOrEqual(reasonBox.y + reasonBox.height - 1);
    const rowBox = (await row.boundingBox())!;
    expect(reasonBox.width, `${name}: the reason takes most of the row`).toBeGreaterThan(rowBox.width * 0.6);
    expect(await row.locator(".availability-activity-open").evaluate(button =>
      button.firstElementChild!.getBoundingClientRect().left - button.getBoundingClientRect().left), `${name}: the row reads from its start`).toBeLessThanOrEqual(1);
  }
  const overflow = await page.evaluate(() => [document.documentElement, document.body, ...document.querySelectorAll(".content, .settings-pane, .availability-body, .availability-activity-list")]
    .map(element => element.scrollWidth - element.clientWidth));
  expect(Math.max(...overflow), "No horizontal overflow on the page or in the list").toBeLessThanOrEqual(0);
}

for (const width of [320, 360, 390]) {
  for (const mode of ["light", "dark"]) {
    test(`wraps unavailable activities and their reasons without sideways scrolling at ${width}px in ${mode}`, async ({ page }) => {
      await open(page, mode, width, 900, "&short&installed");
      await page.getByPlaceholder("Filter activities…").fill("Approval");
      await expectWholeRows(page);
      const unresolved = page.locator(".availability-unresolved-list strong").filter({ hasText: "WaitForApprovalRemovedSince" });
      await unresolved.scrollIntoViewIfNeeded();
      expect(await unresolved.evaluate(element => element.scrollWidth - element.clientWidth), "The unresolved key wraps").toBeLessThanOrEqual(0);
      // A short row reads from its start too, rather than centring its name.
      await page.getByPlaceholder("Filter activities…").fill("Fixture activity 003");
      const short = page.locator(".availability-activity-row").filter({ hasText: "Fixture activity 003" });
      const offset = await short.locator(".availability-activity-open").evaluate(button =>
        button.firstElementChild!.getBoundingClientRect().left - button.getBoundingClientRect().left);
      expect(offset, "A short row reads from its start").toBeLessThanOrEqual(1);
      await page.getByPlaceholder("Filter activities…").fill("Approval");
      await page.getByRole("button", { name: /Send Approval Reminder Email/ }).click();
      const title = page.getByRole("complementary", { name: "Send Approval Reminder Email details", exact: true }).getByRole("heading", { level: 4 });
      await title.scrollIntoViewIfNeeded();
      expect(await title.evaluate(element => element.scrollWidth - element.clientWidth), "The details title is not cut short").toBeLessThanOrEqual(0);
    });
  }
}

test("wraps unavailable activities beside open details in a narrow window", async ({ page }) => {
  await open(page, "light", 970, 900, "&short&installed");
  await page.getByPlaceholder("Filter activities…").fill("Approval");
  await page.getByRole("button", { name: /Send Approval Reminder Email/ }).click();
  await expect(page.getByRole("complementary", { name: "Send Approval Reminder Email details", exact: true })).toBeVisible();
  await expectWholeRows(page);
});

for (const width of [1440, 320]) {
  test(`stops a long description after four lines at ${width}px`, async ({ page }) => {
    await open(page, "light", width, 900, "&short");
    const description = page.locator(".availability-activity-row").filter({ hasText: "Fixture activity 002" }).locator(".availability-activity-description");
    const lines = await description.evaluate(element => ({
      shown: element.clientHeight / parseFloat(getComputedStyle(element).lineHeight),
      cut: element.scrollHeight > element.clientHeight
    }));
    expect(lines.shown).toBeLessThanOrEqual(4.05);
    expect(lines.cut).toBe(true);
  });
}

test("keeps a row on one line in a wide list", async ({ page }) => {
  await open(page, "light", 1440, 900, "&short&installed");
  await page.getByPlaceholder("Filter activities…").fill("Wait For Approval");
  const row = page.locator(".availability-activity-row").filter({ hasText: "Wait For Approval" });
  const reason = (await row.locator(".availability-activity-description").boundingBox())!;
  const toggle = (await row.getByRole("switch").boundingBox())!;
  expect(toggle.y, "The switch sits beside the reason, not below it").toBeLessThan(reason.y + reason.height);
  expect(toggle.x, "The switch sits after the reason").toBeGreaterThan(reason.x + reason.width);
});

// Whether the whole row shows: below its category's sticky header and inside every area that scrolls it.
function shownWhole(element: Element) {
  const box = element.getBoundingClientRect();
  const header = element.closest(".availability-group")!.querySelector(".availability-group-header")!.getBoundingClientRect();
  if (box.top < header.bottom - 0.5) return false;
  for (let area = element.parentElement; area; area = area.parentElement) {
    if (!/auto|scroll/.test(getComputedStyle(area).overflowY)) continue;
    const top = area.getBoundingClientRect().top + area.clientTop;
    if (box.top < top - 0.5 || box.bottom > top + area.clientHeight + 1) return false;
  }
  return true;
}

test("keeps the selected row in view when its details narrow the list", async ({ page }) => {
  await open(page, "light", 1100, 800);
  const row = page.locator(".availability-activity-row").filter({ hasText: "Fixture activity 006" });
  await row.locator(".availability-activity-open").click();
  await expect(page.getByRole("complementary", { name: "Fixture activity 006 details", exact: true })).toBeVisible();
  await expect.poll(() => row.evaluate(shownWhole), { message: "The whole selected row stays inside the list's visible area" }).toBe(true);
});

test("brings a selected row out from under its category header", async ({ page }) => {
  await open(page, "light", 1440, 800);
  const row = page.locator(".availability-activity-row").filter({ hasText: "Fixture activity 020" });
  // Scroll the list until the row's top slides under the sticky header, then open it from the part still showing.
  await row.evaluate(element => {
    const list = element.closest(".availability-activity-list")!;
    const header = element.closest(".availability-group")!.querySelector(".availability-group-header")!;
    list.scrollTop += element.getBoundingClientRect().top - (header.getBoundingClientRect().bottom - 12);
  });
  expect(await row.evaluate(shownWhole), "The row starts partly under the header").toBe(false);
  await row.locator(".availability-activity-open").dispatchEvent("click");
  await expect(page.getByRole("complementary", { name: "Fixture activity 020 details", exact: true })).toBeVisible();
  await expect.poll(() => row.evaluate(shownWhole), { message: "The selected row shows below its category header" }).toBe(true);
});

// Whether an element shows whole inside every area that scrolls it.
function inView(element: Element) {
  const box = element.getBoundingClientRect();
  for (let area = element.parentElement; area; area = area.parentElement) {
    if (!/auto|scroll/.test(getComputedStyle(area).overflowY)) continue;
    const top = area.getBoundingClientRect().top + area.clientTop;
    if (box.top < top - 0.5 || box.bottom > top + area.clientHeight + 1) return false;
  }
  return true;
}

for (const width of [360, 390]) {
  test(`shows each row and the opened details whole in a short phone workspace at ${width}px`, async ({ page }) => {
    await open(page, "light", width, 640, "&short&installed");
    await page.getByPlaceholder("Filter activities…").fill("Approval");
    for (const [name] of blocked) {
      const row = page.locator(".availability-activity-row").filter({ hasText: name });
      await row.scrollIntoViewIfNeeded();
      expect(await row.evaluate(inView), `${name}: the whole row can be shown, switch included`).toBe(true);
      expect(await row.locator(".availability-activity-description").evaluate(element => {
        for (let node: Element | null = element; node && !node.matches(".availability-activity-list"); node = node.parentElement)
          if (getComputedStyle(node).opacity !== "1") return false;
        return true;
      }), `${name}: the locked row's reason is not dimmed`).toBe(true);
    }
    await page.getByRole("button", { name: /Send Approval Reminder Email/ }).click();
    const details = page.getByRole("complementary", { name: "Send Approval Reminder Email details", exact: true });
    await expect.poll(() => details.locator(".availability-details-header").evaluate(inView), { message: "Opening details shows their title" }).toBe(true);
    await expect.poll(() => details.locator(".availability-details-status").evaluate(inView), { message: "and the reason below it" }).toBe(true);
  });
}

// This fixture's page scrolls inside a fixed height below its header. In Studio's Settings the page takes its content's
// height and .content scrolls it, so the list box has to fit .content.
const growLikeSettings = (page: Page) => page.addStyleTag({ content: ".availability-page { height: auto; }" });

for (const [width, height] of [[360, 640], [390, 844], [768, 1024]] as const) {
  test(`keeps a long list in a box the page shows whole, scrolling on its own, at ${width}×${height}`, async ({ page }) => {
    await open(page, "light", width, height);
    await growLikeSettings(page);
    const list = page.locator(".availability-activity-list");
    await expect.poll(async () => {
      await list.evaluate(element => element.scrollIntoView({ block: "center" }));
      return list.evaluate(inView);
    }, { message: "The whole list box fits the page's scroll area" }).toBe(true);
    expect(await list.evaluate(element => element.scrollHeight > element.clientHeight), "The long list scrolls inside its box").toBe(true);
  });
}

test("keeps the selected row in view beside its details' title and reason on a phone", async ({ page }) => {
  await open(page, "light", 360, 640);
  await growLikeSettings(page);
  const list = page.locator(".availability-activity-list");
  await expect.poll(async () => {
    await list.scrollIntoViewIfNeeded();
    return list.evaluate(inView);
  }).toBe(true);
  const row = page.locator(".availability-activity-row").filter({ hasText: "Fixture activity 020" });
  // The row sits just under the category header, at the top of the list box; the details open below the list.
  await row.evaluate(element => {
    const list = element.closest(".availability-activity-list")!;
    const header = element.closest(".availability-group")!.querySelector(".availability-group-header")!;
    list.scrollTop += element.getBoundingClientRect().top - (header.getBoundingClientRect().bottom + 1);
  });
  await row.locator(".availability-activity-open").dispatchEvent("click");
  const details = page.getByRole("complementary", { name: "Fixture activity 020 details", exact: true });
  await expect.poll(() => details.locator(".availability-details-status").evaluate(inView), { message: "The details' title and reason show" }).toBe(true);
  expect(await row.evaluate(shownWhole), "The selected row stays in view").toBe(true);
});

test("keeps a tall selected row's name below its category header when the list box is short", async ({ page }) => {
  await open(page, "light", 390, 844);
  const list = page.locator(".availability-activity-list");
  // A short box, as on a phone about 375 px tall (40dvh): shorter than the header and row 002 together.
  await list.evaluate(element => { (element as HTMLElement).style.maxHeight = "150px"; });
  await list.scrollIntoViewIfNeeded();
  const row = page.locator(".availability-activity-row").filter({ hasText: "Fixture activity 002" });
  await row.evaluate(element => {
    const box = element.closest(".availability-activity-list")!;
    const header = element.closest(".availability-group")!.querySelector(".availability-group-header")!;
    box.scrollTop += element.getBoundingClientRect().top - (header.getBoundingClientRect().bottom + 1);
  });
  await row.locator(".availability-activity-open").dispatchEvent("click");
  await expect(page.getByRole("complementary", { name: "Fixture activity 002 details", exact: true })).toBeVisible();
  await expect.poll(() => row.evaluate(element => {
    const header = element.closest(".availability-group")!.querySelector(".availability-group-header")!.getBoundingClientRect();
    return element.getBoundingClientRect().top >= header.bottom - 0.5;
  }), { message: "The row's name stays below the header" }).toBe(true);
});

test("leaves the list where it is when focus reaches a stuck category header after details were open", async ({ page }) => {
  await open(page, "light", 1440, 800);
  await page.locator(".availability-activity-row").filter({ hasText: "Fixture activity 006" }).locator(".availability-activity-open").click();
  await page.getByRole("complementary", { name: "Fixture activity 006 details", exact: true }).getByRole("button", { name: "Close details", exact: true }).click();
  const list = page.locator(".availability-activity-list");
  await list.evaluate(element => { element.scrollTop = 1000; });
  await page.getByRole("switch", { name: /^Toggle the \d+ listed Primitives activities$/ }).focus();
  expect(await list.evaluate(element => element.scrollTop), "The stuck header's switch is already in view").toBe(1000);
});

test("puts search before the Hidden only filter and stacks the mode cards only at phone width", async ({ page }) => {
  for (const width of [320, 360, 1440]) {
    await open(page, "light", width, 900, "&short");
    const search = page.getByPlaceholder("Filter activities…");
    const hiddenOnly = page.getByRole("button", { name: "Hidden only" });
    expect(await search.evaluate((element, toggle) => Boolean(element.compareDocumentPosition(toggle!) & Node.DOCUMENT_POSITION_FOLLOWING),
      await hiddenOnly.elementHandle()), `${width}px: search comes first in the tab order`).toBe(true);
    const searchBox = (await search.boundingBox())!, toggleBox = (await hiddenOnly.boundingBox())!;
    expect(toggleBox.y >= searchBox.y + searchBox.height - 1 || toggleBox.x >= searchBox.x + searchBox.width - 1,
      `${width}px: Hidden only reads after search`).toBe(true);
    const [allExcept, only] = await page.locator(".availability-mode > button").evaluateAll(buttons => buttons.map(button => button.getBoundingClientRect().toJSON()));
    if (width < 480) expect(only.top, "The mode cards stack at phone width").toBeGreaterThanOrEqual(allExcept.bottom - 1);
    else expect(only.top, "The mode cards sit side by side on a desktop").toBeCloseTo(allExcept.top, 0);
    const [allExceptIcon, onlyIcon] = await page.locator(".availability-mode > button > svg").evaluateAll(icons => icons.map(icon => icon.getBoundingClientRect().left - icon.parentElement!.getBoundingClientRect().left));
    expect(onlyIcon, `${width}px: both cards start their content at the same inset`).toBeCloseTo(allExceptIcon, 0);
    const tools = (await page.locator(".availability-section-tools").boundingBox())!;
    expect((await page.locator(".availability-search").boundingBox())!.width, `${width}px: the search field leaves room for a typed name, or takes its whole line`)
      .toBeGreaterThanOrEqual(Math.min(200, tools.width - 1));
  }
});
