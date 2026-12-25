/* Run the composed Studio host with owned files and a disposable Chrome profile. */
const { chromium, expect } = require("@playwright/test");
const { spawn } = require("node:child_process");
const fs = require("node:fs");
const path = require("node:path");
const os = require("node:os");
const assert = require("node:assert/strict");
const { once } = require("node:events");
const evidence = path.resolve(process.argv[2] || fs.mkdtempSync(path.join(os.tmpdir(), "studio-evidence-")));
const host = path.resolve(process.argv[3] || path.join(__dirname, "bin/Release/net10.0/ElsaScript.Studio.dll"));
const temp = fs.mkdtempSync(path.join(os.tmpdir(), "studio-host-"));

async function serve(options, test) {
  const child = spawn("dotnet", [host, ...options], { cwd: temp, stdio: ["ignore", "pipe", "inherit"] });
  const exited = once(child, "exit");
  try {
    let output = "";
    const url = await new Promise((resolve, reject) => {
      const timer = setTimeout(() => reject(new Error("Studio startup timed out: " + output)), 30000);
      child.stdout.on("data", chunk => {
        output += chunk;
        const match = output.match(/ElsaScript Studio (http:\/\/127\.0\.0\.1:\d+\/elsascript)/);
        if (match) { clearTimeout(timer); resolve(match[1]); }
      });
      child.once("exit", () => { clearTimeout(timer); reject(new Error(output)); });
    });
    console.log("Host", url);
    await test(url);
  } finally {
    child.kill("SIGTERM");
    await exited;
  }
}
fs.mkdirSync(evidence, { recursive: true });
const folder = path.join(temp, "Connected");
fs.cpSync(path.resolve(__dirname, "../Demo/Connected"), folder, { recursive: true });
const options = ["--host", folder, "--write"];
async function main() {
  const browser = await chromium.launch(process.env.PW_CHANNEL ? { channel: process.env.PW_CHANNEL } : {});
  console.log("Chromium", browser.version());
  const errors = [];
  async function visit(url, width, mode) {
    const page = await browser.newPage({ viewport: { width, height: 940 }, colorScheme: mode });
    page.on("pageerror", e => errors.push(e.message));
    page.setDefaultTimeout(9000);
    await page.addInitScript(m => localStorage.setItem("elsa-studio-theme-mode", m), mode);
    await page.goto(url);
    await page.locator(".es-workspace:visible").waitFor();
    return page;
  }
  async function capture(page, name) {
    await page.evaluate(() => document.fonts.ready);
    await page.waitForTimeout(140);
    await page.screenshot({path: path.join(evidence, name + ".png")});
    const overflow = await page.locator(".es-workspace:visible").evaluate(el => el.scrollWidth - el.clientWidth);
    assert.ok(overflow <= 1, name + " overflows by " + overflow);
    console.log("Captured", name);
  }
  try {
    let shippingRun, invoiceRun;
    await serve(options, async url => {
      const p = await visit(url, 1440, "light");
      const source = p.locator(".cm-content").first();
      const choose = p.getByLabel("Workflow file");
      const button = name => p.getByRole("button", {name, exact:true});
      const publish = button("Publish and run");
      const back = button("Back to editor");
      const selected = p.getByLabel("Workflow run", {exact:true});
      const edit = async text => {
        await source.click();
        await p.keyboard.press("ControlOrMeta+a");
        await p.keyboard.insertText(text);
      };
      await choose.selectOption("Shipping.elsa");
      await expect(publish).toBeEnabled();
      await button("Studio canvas").click();
      await expect(p.locator(".es-card button").filter({hasText:"quote"}).first()).toBeVisible();
      await capture(p,"shipping");
      await publish.click();
      await expect(p.getByLabel("Workflow result")).toContainText('"cost":100');
      await expect(p.getByLabel("Workflow result")).toContainText('"outcome":"Oversize"');
      shippingRun = await selected.inputValue();
      const step = p.locator(".es-history-step").filter({hasText:"quote"});
      await step.focus();
      await p.keyboard.press("Enter");
      await expect(p.locator(".es-pinned [data-call]")).toHaveText("quote");
      await capture(p,"shipping-result");
      await back.click();
      await expect(choose).toHaveValue("Shipping.elsa");
      await choose.selectOption("Parcel.elsa");
      await expect(source).toContainText("labelParcel");
      const file = path.join(folder, "Parcel.elsa");
      const parcel = fs.readFileSync(file, "utf8");
      await edit(parcel.replaceAll("labelParcel","internalRate"));
      await expect(p.locator(".es-warning")).toContainText("does not expose");
      await expect(publish).toBeDisabled();
      await capture(p, "excluded");
      await edit(parcel.replace('"Amsterdam"', '42'));
      await expect(p.locator(".es-warning")).toContainText("String");
      await expect(publish).toBeDisabled();
      await edit(parcel.slice(parcel.indexOf("@id")).replace("labelParcel", "lab"));
      await p.locator(".es-token-call").filter({hasText:"lab"}).first().click();
      await p.keyboard.press("Control+Space");
      const menu = p.locator(".cm-tooltip-autocomplete");
      const suggestion = menu.getByRole("option").filter({hasText:"labelParcel"});
      await expect(suggestion).toContainText("from Fulfillment");
      await expect(menu).not.toContainText("internalRate");
      await capture(p,"auto-import");
      await suggestion.click();
      await expect(source).toContainText('import { labelParcel } from "Fulfillment"');
      await expect(p.locator(".es-card button").filter({hasText:"labelParcel"}).first()).toBeVisible();
      if (await button("Save").isEnabled()) await button("Save").click();
      await expect(publish).toBeEnabled();
      fs.appendFileSync(file, "\n");
      await publish.click();
      await expect(p.locator(".es-warning")).toContainText("changed on disk");
      await expect(p.locator(".es-warning")).toContainText("before publishing");
      await expect(p.getByText("Changed on disk", {exact:true})).toBeVisible();
      await expect(publish).toBeDisabled();
      await capture(p, "conflict");
      await button("Reload").click();
      await expect(publish).toBeEnabled();
      await publish.click();
      await expect(p.locator(".es-result")).toContainText("Parcel to Amsterdam");
      await capture(p,"parcel");
      await back.click();
      await expect(source).toBeVisible();
      await source.click();
      await p.keyboard.press("ControlOrMeta+End");
      await p.keyboard.insertText("// unsaved note");
      await button("Runs").click();
      await back.click();
      await expect(source).toContainText("unsaved note");
      await source.focus();
      await p.keyboard.insertText(" here");
      await expect(source).toContainText("unsaved note here");
      await p.keyboard.press("ControlOrMeta+z");
      if ((await source.innerText()).includes("unsaved note")) await p.keyboard.press("ControlOrMeta+z");
      await expect(source).not.toContainText("unsaved note");
      await expect(publish).toBeEnabled();
      await choose.selectOption("Invoice.elsa");
      await expect(publish).toBeEnabled();
      await p.getByText("Workflow inputs", {exact:true}).click();
      const inputs = p.getByLabel("Input JSON");
      await inputs.fill("{}");
      await publish.click();
      await expect(p.locator(".es-warning")).toContainText("Arguments do not match");
      await inputs.fill('{"invoice":{"id":"INV-1042"}}');
      await publish.click();
      await expect(button("Approve")).toBeVisible();
      invoiceRun = await selected.inputValue();
      await expect(p.locator(".es-result")).toContainText("INV-1042");
      await capture(p,"approval");
      await p.close();
    });
    fs.writeFileSync(path.join(folder, "Shipping.elsa"), '@id("example.shipping")\nworkflow Shipping() { return 7 }\n');
    await serve(options, async url => {
      const p = await visit(url, 1280, "dark");
      const button = name => p.getByRole("button", {name, exact:true});
      await button("Runs").click();
      const select = p.getByLabel("Workflow run", {exact:true});
      await expect(select.locator("option")).toHaveCount(3);
      await select.selectOption(shippingRun);
      await expect(p.locator(".es-pinned")).toContainText('upperCase("nl")');
      await capture(p,"pinned-after-restart");
      await p.setViewportSize({width:390,height:844});
      await capture(p,"shipping-narrow");
      await p.setViewportSize({width:1280,height:940});
      await select.selectOption(invoiceRun);
      await expect(p.locator(".es-result")).toContainText("INV-1042");
      await capture(p,"approval-after-restart");
      await button("Approve").click();
      await expect(p.locator(".es-result")).toContainText("Waiting for timer",{timeout:30000});
      await capture(p,"timer");
      await p.setViewportSize({width:390,height:844});
      await capture(p,"timer-narrow");
      await expect(p.locator(".es-result")).toContainText("Delivered",{timeout:45000});
      await expect(p.locator(".es-history-step")).toHaveCount(5);
      await capture(p,"delivered-narrow");
      await button("Back to editor").click();
      await expect(button("Publish and run")).toBeEnabled();
      await expect(p.locator(".cm-content").first()).toBeVisible();
      await capture(p,"editor-narrow");
      await p.close();
    });
    const blank = path.join(temp, "empty");
    fs.mkdirSync(blank);
    await serve(["--host", blank, "--write"], async url => {
      const p = await visit(url, 1280, "light");
      const button = name => p.getByRole("button", {name, exact:true});
      await button("Runs").click();
      await expect(p.locator(".es-history")).toContainText("No runs yet");
      await button("Back to editor").click();
      await button("New script").click();
      await p.getByLabel("Workflow ID").fill("team.greeting");
      await button("Create draft").click();
      await expect(button("Publish and run")).toBeDisabled();
      await button("Save").click();
      await button("Publish and run").click();
      await expect(p.locator(".es-result")).toContainText("Hello, Elsa!");
      await capture(p, "new-script");
      await p.close();
    });
    assert.deepEqual(errors, []);
    console.log("PASS  connected editor, optional overrides, automatic registration, policy, real execution and pinned history across restart");
  } finally { await browser.close(); fs.rmSync(temp, {recursive:true,force:true}); }
}
main().catch(e => { console.error(e); process.exitCode = 1; });
