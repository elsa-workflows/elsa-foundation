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
const temp = fs.mkdtempSync(path.join(os.tmpdir(), "invoice-history-"));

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
const reports = path.resolve(process.argv[4]);
fs.mkdirSync(evidence, { recursive: true });
function exportRun(name) {
  const snapshot = fs.readFileSync(path.join(reports, name + ".json"), "utf8");
  const report = JSON.parse(snapshot);
  fs.writeFileSync(path.join(temp, report.run + ".json"), snapshot);
  return report;
}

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
    await page.locator(".es-history").waitFor();
    return page;
  }
  async function capture(page, name) {
    await page.evaluate(() => document.fonts.ready);
    await page.waitForTimeout(140);
    await page.screenshot({path: path.join(evidence, name + ".png")});
    const overflow = await page.locator(".es-workspace").evaluate(el => el.scrollWidth - el.clientWidth);
    assert.ok(overflow <= 1, name + " overflows by " + overflow);
    console.log("Captured", name);
  }
  try {
    await serve(["--runs", temp], async url => {
      const p = await visit(url, 1440, "light");
      const refresh = () => p.locator(".es-history").getByRole("button", {name: "Refresh"}).click();
      const line = n => expect(p.locator(".es-pinned [aria-current]")).toHaveAttribute("data-line", String(n));
      await expect(p.getByText(/No runs yet/)).toBeVisible();
      await capture(p, "empty");
      const started = exportRun("approval");
      await refresh();
      await expect(p.getByText("Awaiting approval", {exact:true})).toBeVisible();
      await line(8);
      await capture(p, "approval");
      exportRun("retry");
      await refresh();
      await line(14);
      await expect(p.getByText("Waiting for retry")).toBeVisible();
      await capture(p, "retry");
      exportRun("completed");
      await refresh();
      await line(19);
      await expect(p.locator(".es-history-step")).toHaveCount(5);
      await expect(p.locator(".es-pinned")).toContainText("Delivered");
      await expect(p.locator(".es-pinned")).not.toContainText("Revised result");
      const failure = p.locator('.es-history-step[data-phase="failed"]');
      await failure.focus();
      await p.keyboard.press("Enter");
      await expect(failure).toHaveAttribute("aria-pressed", "true");
      await line(15);
      await expect(p.locator(".es-pinned [data-call]")).toHaveText("sendInvoice");
      await capture(p, "failed-attempt");
      await p.locator(".es-history-step").filter({hasText:"Attempt 2"}).click();
      await line(15);
      await expect(failure).toHaveAttribute("aria-pressed", "false");
      await expect(p.locator(".es-history [contenteditable=true],.es-history textarea")).toHaveCount(0);
      await p.getByText("Run details").click();
      await expect(p.locator(".es-history details")).toContainText(started.artifact);
      await capture(p, "details");
      await p.getByText("Run details").click();
      const rejected = exportRun("rejected");
      await refresh();
      const picker = p.getByLabel("Workflow run", {exact: true});
      await expect(picker.locator("option")).toHaveCount(2);
      await expect(picker).toHaveValue(started.run);
      await picker.selectOption(rejected.run);
      await line(12);
      await expect(p.locator(".es-pinned")).toContainText("Revised result");
      await capture(p, "rejected");
      fs.writeFileSync(path.join(temp, rejected.run + ".json"), "{");
      await refresh();
      await expect(p.locator(".es-history").getByRole("alert")).toContainText("last readable snapshot");
      await capture(p, "snapshot-error");
      exportRun("rejected");
      await refresh();
      await expect(p.locator(".es-history").getByRole("alert")).toHaveCount(0);
      await p.close();
      for (const [mode, width] of [["dark", 1280], ["light", 430]]) {
        const q = await visit(url, width, mode);
        await q.getByLabel("Workflow run",{exact:true}).selectOption(started.run);
        await expect(q.locator(".es-history-step")).toHaveCount(5);
        await capture(q, mode + "-" + width);
        await q.locator(".es-history-step").filter({hasText:"Attempt 2"}).click();
        await expect(q.locator(".es-pinned [aria-current]")).toBeInViewport();
        if (width < 500) await capture(q, "narrow-source");
        await q.close();
      }
    });
    assert.deepEqual(errors, []);
    console.log("PASS · real exports, approval, timer, source links, multiple runs, keyboard, refresh and recovery");
  } finally { await browser.close(); fs.rmSync(temp, {recursive:true,force:true}); }
}
main().catch(e => { console.error(e); process.exitCode = 1; });
