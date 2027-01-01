const { chromium, expect: base } = require(process.env.PW || "../../../studio/node_modules/@playwright/test")
const assert = require("node:assert/strict")
const fs = require("node:fs/promises")
const expect = base.configure({ timeout: 11000 })

async function verify(browser, url) {
  const page = await browser.newPage({ viewport: { width: 1370, height: 890 } })
  page.setDefaultTimeout(11000)
  const errors = []
  page.on("pageerror", (error) => errors.push(error.message))
  page.on("dialog", (dialog) => dialog.accept())
  const button = (name) => page.getByRole("button", { name, exact: true })
  const click = (name) => button(name).click()
  const field = (name) => page.getByLabel(name, { exact: true })
  const output = page.locator(".designer .output")
  const problem = output.locator(".problem")
  const cards = page.locator(".react-flow__node")
  const node = (id) => cards.and(page.locator('[data-id="' + id + '"]'))
  const open = async () => {
    await button("Designer").click({ timeout: 45000 })
    await click("BPMN")
  }
  const files = async (name) => {
    await click("BPMN files")
    await click(name)
  }
  const importFile = async (xml) => {
    await click("BPMN files")
    await page
      .locator("dialog input[type=file]")
      .setInputFiles({ name: "order.bpmn", mimeType: "application/xml", buffer: Buffer.from(xml) })
    await expect(page.locator("dialog")).toHaveCount(0)
  }
  const exportFile = async () => {
    const [file] = await Promise.all([
      page.waitForEvent("download"),
      page.getByRole("link", { name: "Export BPMN XML" }).click(),
    ])
    assert.match(file.suggestedFilename(), /\.bpmn$/)
    return fs.readFile(await file.path(), "utf8")
  }
  const decide = async (action, value) => {
    await click("Run workflow")
    await expect(output.locator(".task")).toBeVisible()
    await expect(node("Review")).toHaveClass(/Waiting/)
    await expect(node("Join")).toHaveClass(/Completed/)
    await click(action)
    await expect(output.locator(".result")).toHaveText(value)
  }
  const approved = "TRACK-P-102",
    declined = "team@example.org · Order declined"
  await page.goto(url)
  await open()
  await expect(cards).toHaveCount(10)
  await page.setViewportSize({ width: 390, height: 844 })
  await expect(node("Review")).toBeInViewport({ ratio: 0.9999 })
  await expect(node("End")).toBeInViewport({ ratio: 0.9999 })
  await page.setViewportSize({ width: 1370, height: 890 })
  await click("Run workflow")
  await expect(output).toContainText("Advancing time by 2h")
  await expect(node("Join")).toHaveClass(/Waiting/)
  await expect(node("Review")).not.toHaveClass(/Completed/)
  await click("Approve")
  await expect(output.locator(".result")).toHaveText(approved)
  await expect(output).not.toContainText("sendEmail")
  await expect(node("Ship")).toHaveClass(/Completed/)
  await expect(node("Decline")).not.toHaveClass(/Completed/)
  await decide("Reject", declined)
  await expect(output).not.toContainText("shipOrder")
  await output.locator(".trace").last().click()
  await expect(field("Name")).toHaveValue("Send email")
  console.log("Parallel split, virtual timer, blocked join, approval, rejection and log navigation passed")
  await node("Decision").click()
  await click("Swap outcomes")
  await decide("Approve", declined)
  await node("Timer").click()
  await field("Timer duration").fill("PT45M")
  await node("Review").click()
  await field("Title").fill('Review "A" & B <500')
  await click("Save draft")
  const xml = await exportFile()
  assert.match(xml, /bpmndi:BPMNShape/)
  assert.match(xml, /timeDuration>PT45M/)
  assert.match(xml, /elsa:inputs/)
  await files("New BPMN process")
  await expect(cards).toHaveCount(0)
  await importFile(xml)
  await expect(cards).toHaveCount(10)
  await decide("Reject", approved)
  await expect(output).toContainText("45m virtual time")
  await expect(output).toContainText("A")
  assert.equal(await exportFile(), xml)
  await page.reload()
  await open()
  await files("Open saved draft")
  assert.equal(await exportFile(), xml)
  for (const [broken, reason] of [
    ["<!DOCTYPE definitions>" + xml, "DTD"],
    [
      xml.replace("bpmn:userTask", "bpmn:scriptTask").replace("/bpmn:userTask", "/bpmn:scriptTask"),
      "scriptTask",
    ],
    [xml.replace(">approved<", ">amount > 100<"), "Unsupported condition"],
    [xml.replace('targetRef="Fork"', 'targetRef="missing"'), "Invalid endpoints"],
  ]) {
    await importFile(broken)
    await expect(problem).toContainText(reason)
    assert.equal(await exportFile(), xml)
  }
  console.log(
    "Gateway changes, escaped input, BPMNDI and bindings round trip, reload and failed-import preservation passed",
  )
  const external =
    '<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" targetNamespace="urn:example"><process id="External"><startEvent id="begin"/><serviceTask id="job" name="Check inventory"/><endEvent id="finish"/><sequenceFlow id="one" sourceRef="begin" targetRef="job"/><sequenceFlow id="two" sourceRef="job" targetRef="finish"/></process></definitions>'
  await importFile(external)
  await expect(problem).toContainText("Choose a simulated activity")
  await node("job").click()
  await field("Simulated activity").selectOption({ label: "Stock On Hand" })
  await click("Run workflow")
  await expect(output.locator(".result")).toHaveText("12")
  await files("New BPMN process")
  for (const kind of ["Start event", "Ship Order", "End event"]) await click("Add " + kind)
  await expect(cards).toHaveCount(3)
  await cards.first().click()
  await field("Connect to destination").selectOption({ label: "2. Ship Order" })
  await cards.nth(1).click()
  await field("Connect to destination").selectOption({ label: "3. End event" })
  await click("Auto-layout")
  await click("Run workflow")
  await expect(output.locator(".result")).toHaveText(approved)
  await click("Sequence")
  await click("BPMN")
  await expect(cards).toHaveCount(3)
  await page.setViewportSize({ width: 390, height: 844 })
  await click("Properties")
  await field("Order").fill("P-103")
  await click("Canvas")
  await click("Run workflow")
  await expect(output.locator(".result")).toHaveText("TRACK-P-103")
  await expect(output).toBeInViewport({ ratio: 1 })
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth), 0)
  assert.deepEqual(errors, [])
  console.log("External process binding, new BPMN process, mode switching and mobile editing passed")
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
