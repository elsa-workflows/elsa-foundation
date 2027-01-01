const { chromium, expect: base } = require(process.env.PW || "../../../studio/node_modules/@playwright/test")
const assert = require("node:assert/strict")
const fs = require("node:fs/promises")
const expect = base.configure({ timeout: 10000 })

async function verify(browser, url) {
  const page = await browser.newPage({ viewport: { width: 1370, height: 890 } })
  page.setDefaultTimeout(11000)
  const errors = []
  page.on("pageerror", (e) => errors.push(e.message))
  page.on("dialog", (d) => d.accept())
  const button = (name) => page.getByRole("button", { name, exact: true })
  const click = (name) => button(name).click()
  const field = (name) => page.getByLabel(name, { exact: true })
  const cards = page.locator(".react-flow__node")
  const card = (name) => cards.filter({ hasText: name })
  const output = page.locator(".designer .output")
  const problem = page.locator(".designer .problem")
  const run = async (value, decision) => {
    await click("Run workflow")
    if (decision) await click(decision)
    await expect(output.locator(".result")).toHaveText(value)
  }
  const open = async () => {
    await button("Designer").click({ timeout: 45000 })
    await click("Flowchart")
  }
  const files = async (name) => {
    await click("Flowchart files")
    await click(name)
  }
  const link = (outcome, label) => field(outcome + " connection").selectOption({ label })
  const inspect = async (name) => {
    await card(name).locator(".wf-node").click()
    await expect(page.locator(".visual-properties h3").first()).toHaveText(name)
  }
  const definition = async () =>
    JSON.parse(
      decodeURIComponent(
        (await page.getByRole("link", { name: "Download definition" }).getAttribute("href")).split(",")[1],
      ),
    )
  const drag = async (from, to) => {
    const a = await from.boundingBox(),
      b = await to.boundingBox()
    await page.mouse.move(a.x + a.width / 2, a.y + a.height / 2)
    await page.mouse.down()
    await page.mouse.move(b.x + b.width / 2, b.y + b.height / 2, { steps: 18 })
    await page.mouse.up()
  }
  await page.goto(url)
  await open()
  await expect(cards).toHaveCount(4)
  await run("#orders · TRACK-P-102", "Approve")
  await expect(output).not.toContainText("sendEmail")
  await expect(card("Ship Order")).toContainText("Completed")
  await expect(card("Send Email")).not.toContainText("Completed")
  await run("team@example.org · Order declined", "Reject")
  await expect(output).not.toContainText("shipOrder")
  await expect(card("Send Email")).toContainText("Completed")
  await field("Approve connection").selectOption("")
  await expect(button("Run workflow")).toBeDisabled()
  await expect(problem).toContainText("Approve connection")
  await drag(
    card("Request Approval").locator(".source[data-handleid=Approve]"),
    card("Ship Order").locator(".target"),
  )
  await expect(button("Run workflow")).toBeEnabled()
  await run("#orders · TRACK-P-102", "Approve")
  console.log("Both approval outcomes, skipped activities and real canvas reconnection passed")
  await link("Reject", "4. Post Message")
  await expect(problem).toContainText("connection from the start")
  await inspect("Send Email")
  await click("Delete step")
  await expect(problem).toContainText("matching result")
  await expect(button("Run workflow")).toBeDisabled()
  await files("New flowchart")
  for (const name of ["Post Message", "At Least", "Stock On Hand", "Send Email"]) await click("Add " + name)
  await expect(button("Run workflow")).toBeDisabled()
  await inspect("Stock On Hand")
  await click("Make start")
  await link("Done", "2. At Least")
  await inspect("At Least")
  await field("Value source").selectOption({ label: "3. Stock On Hand" })
  await link("True", "1. Post Message")
  await link("False", "4. Send Email")
  await click("Auto-layout")
  await run("#orders · Order received")
  await field("Threshold").fill("13")
  await run("team@example.org · Order update")
  await link("False", "3. Stock On Hand")
  await expect(problem).toContainText("connection from the start")
  await inspect("Send Email")
  await click("Delete step")
  await click("Run workflow")
  await expect(problem).toContainText("Stopped the loop")
  await inspect("At Least")
  await field("Threshold").fill("10")
  await run("#orders · Order received")
  await inspect("Post Message")
  await link("Done", "3. Stock On Hand")
  await expect(problem).toContainText("Every loop")
  await field("Done connection").selectOption("")
  await click("Auto-layout")
  const before = (await definition()).rootActivity.layout
  await expect(card("Post Message")).toBeInViewport({ ratio: 1 })
  await card("Post Message").hover()
  const box = await card("Post Message").boundingBox()
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2)
  await page.mouse.down()
  await page.mouse.move(box.x + box.width / 2 + 44, box.y + box.height / 2 - 36, { steps: 10 })
  await page.mouse.up()
  await expect.poll(async () => (await definition()).rootActivity.layout).not.toEqual(before)
  await click("Save draft")
  const [download] = await Promise.all([
    page.waitForEvent("download"),
    page.getByRole("link", { name: "Download definition" }).click(),
  ])
  const doc = JSON.parse(await fs.readFile(await download.path(), "utf8"))
  assert.equal(doc.rootActivity.structure.kind, "elsa.flowchart.structure")
  assert.equal(
    doc.rootActivity.structure.payload.startNodeId,
    doc.rootActivity.structure.payload.activities[2].nodeId,
  )
  await click("Sequence")
  await expect(page.locator(".wf-sequence-step")).toHaveCount(2)
  await click("Flowchart")
  await expect(cards).toHaveCount(3)
  await page.reload()
  await open()
  await files("Open saved draft")
  assert.deepEqual((await definition()).rootActivity.layout, doc.rootActivity.layout)
  await run("#orders · Order received")
  await files("New flowchart")
  await click("Flowchart files")
  await page.locator("dialog input[type=file]").setInputFiles(await download.path())
  await run("#orders · Order received")
  doc.rootActivity.structure.payload.connections[0].target.nodeId = "unknown"
  await click("Flowchart files")
  await page
    .locator("dialog input[type=file]")
    .setInputFiles({
      name: "broken.json",
      mimeType: "application/json",
      buffer: Buffer.from(JSON.stringify(doc)),
    })
  await expect(problem).toContainText("Invalid flowchart")
  await expect(cards).toHaveCount(3)
  console.log("Explicit start, data binding, bounded loops, auto-layout and draft round trips passed")
  await files("New flowchart")
  await click("ElsaScript")
  await page.locator(".cm-content").focus()
  await page.keyboard.press("ControlOrMeta+a")
  await page.keyboard.insertText(
    "workflow Example() { return Large(1) }\nexport activity Large(n: Int): Bool { return n > 10 }",
  )
  await click("Use Large in the designer")
  await click("Add Large")
  await click("Add Post Message")
  await click("Add Send Email")
  await inspect("Large")
  await link("True", "2. Post Message")
  await link("False", "3. Send Email")
  await run("team@example.org · Order update")
  await page.setViewportSize({ width: 390, height: 844 })
  await click("Properties")
  await field("N").fill("11")
  await click("Canvas")
  await run("#orders · Order received")
  await expect(output).toBeInViewport({ ratio: 1 })
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth), 0)
  assert.deepEqual(errors, [])
  console.log("Exported Boolean activity and mobile editing passed")
}
;(async () => {
  const browser = await chromium.launch({ channel: process.env.PW_CHANNEL || "chrome" })
  try {
    await verify(browser, process.argv[2])
  } finally {
    await browser.close()
  }
})().catch((error) => {
  console.error(error)
  process.exitCode = 1
})
