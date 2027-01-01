const { chromium, expect: base } = require(process.env.PW || "../../../studio/node_modules/@playwright/test")
const assert = require("node:assert/strict")
const fs = require("node:fs/promises")
const expect = base.configure({ timeout: 10000 })

async function verify(browser, url) {
  const page = await browser.newPage({ viewport: { width: 1370, height: 890 } })
  page.setDefaultTimeout(12500)
  const errors = []
  page.on("pageerror", (e) => errors.push(e.message))
  page.on("dialog", (dialog) => dialog.accept())
  const button = (name) => page.getByRole("button", { name, exact: true })
  const cards = page.locator(".wf-sequence-step")
  const open = async () => {
    await button("Designer").click({ timeout: 45000 })
    await expect(page.locator(".wf-sequence-designer")).toBeVisible()
  }
  const run = async (value) => {
    await button("Run workflow").click()
    await expect(page.locator(".designer .result")).toHaveText(value)
  }
  const files = async (name) => {
    await button("Sequence files").click()
    await button(name).click()
  }
  const fits = async () => {
    await expect(page.locator(".designer .output")).toBeInViewport({ ratio: 1 })
    assert.deepEqual(
      await page.evaluate(() => [
        document.documentElement.scrollWidth - innerWidth,
        document.documentElement.scrollHeight - innerHeight,
        scrollY,
      ]),
      [0, 0, 0],
    )
  }
  await page.goto(url)
  await open()
  await expect(cards).toHaveCount(2)
  await page.getByLabel("Title", { exact: true }).fill("Release order 42")
  await button("Run workflow").click()
  await expect(page.locator(".designer .task")).toContainText("Release order 42")
  await button("Approve").click()
  await expect(page.locator(".designer .result")).toHaveText("#orders · Approve")
  await button("Add Delay").dragTo(page.locator('[data-sequence-insert-index="1"]'))
  await expect(cards.nth(1)).toContainText("Delay")
  await page.getByLabel("Duration", { exact: true }).fill("2h")
  await button("Run workflow").click()
  await button("Reject").click()
  await expect(page.locator(".designer .result")).toHaveText("#orders · Reject")
  await expect(page.locator(".designer .success")).toContainText("2h")
  await button("Move Delay down").click()
  await expect(cards.last()).toContainText("Delay")
  await button("Delete Delay").click()
  await expect(cards).toHaveCount(2)
  await cards.first().click()
  await button("Move Request Approval down").click()
  await expect(page.locator(".designer .problem")).toContainText("earlier step")
  await expect(button("Run workflow")).toBeDisabled()
  await button("Move Request Approval up").click()
  await expect(button("Run workflow")).toBeEnabled()
  await fits()
  console.log("Studio sequence, editing, dependencies, timer and both decisions passed")
  await files("New sequence")
  await button("Try a scripted activity").click()
  await button("Use CheckStock in the designer").click()
  await expect(button("Add ReserveBoth")).toHaveCount(0)
  await button("Add CheckStock").click()
  await expect(page.locator(".visual-type")).toContainText("motors: Int")
  await button("Add Reserve Stock").click()
  await page.getByLabel("Units source").selectOption({ label: "1. CheckStock · motors" })
  await run("true")
  await expect(page.locator(".designer .trace")).toHaveCount(3)
  await button("Save draft").click()
  const [file] = await Promise.all([
    page.waitForEvent("download"),
    page.getByRole("link", { name: "Download definition" }).click(),
  ])
  const definition = JSON.parse(await fs.readFile(await file.path(), "utf8"))
  assert.equal(definition.rootActivity.structure.kind, "elsa.sequence.structure")
  assert.equal(definition.rootActivity.structure.payload.activities.length, 2)
  await page.reload()
  await open()
  await files("Open saved draft")
  await expect(cards.first()).toContainText("CheckStock")
  await expect(page.locator(".designer .result")).toHaveCount(0)
  await run("true")
  await files("New sequence")
  await button("Sequence files").click()
  await page.locator("dialog input[type=file]").setInputFiles(await file.path())
  await expect(cards).toHaveCount(2)
  await run("true")
  await button("Sequence files").click()
  await page.locator("dialog input[type=file]").setInputFiles({
    name: "unsupported.json",
    mimeType: "application/json",
    buffer: Buffer.from(JSON.stringify({ ...definition, format: "unknown" })),
  })
  await expect(page.locator(".designer .problem")).toContainText("playground sequence")
  await expect(cards).toHaveCount(2)
  await cards.first().click()
  await button("Edit activity").click()
  await expect(page.locator(".cm-activeLine")).toContainText("export activity CheckStock")
  console.log("Typed scripted activity, save, reopen, JSON round trip and source navigation passed")
  const editor = page.locator(".cm-content")
  await editor.focus()
  await page.keyboard.press("ControlOrMeta+a")
  await page.keyboard.insertText(
    "workflow Example() { return Double(1) }\nexport activity Double(n: Int): Int { return n + n }",
  )
  await button("Use Double in the designer").click()
  await expect(button("Run workflow")).toBeDisabled()
  await expect(button("Save draft")).toBeDisabled()
  await files("New sequence")
  await button("Add Double").click()
  await page.getByLabel("N", { exact: true }).fill("21")
  await run("42")
  await page.setViewportSize({ width: 390, height: 844 })
  await fits()
  await button("Activities").click()
  await button("Add Stock On Hand").click()
  await button("Properties").click()
  await page.getByLabel("Part", { exact: true }).fill("frame")
  await button("Canvas").click()
  await run("40")
  await fits()
  await button("ElsaScript").click()
  await expect(editor).toContainText("Double")
  assert.deepEqual(errors, [])
  console.log("Custom export, missing export validation and mobile run passed")
}
;(async () => {
  const b = await chromium.launch({ channel: process.env.PW_CHANNEL || "chrome" })
  try {
    await verify(b, process.argv[2])
  } finally {
    await b.close()
  }
})().catch((error) => {
  console.error(error)
  process.exitCode = 1
})
