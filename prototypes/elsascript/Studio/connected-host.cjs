/* Run the composed Studio host with owned files and a disposable Chrome profile. */
const { chromium } = require("@playwright/test");
const { spawn } = require("node:child_process");
const fs = require("node:fs");
const path = require("node:path");
const os = require("node:os");
const assert = require("node:assert/strict");
const { once } = require("node:events");
const evidence = path.resolve(process.argv[2] || fs.mkdtempSync(path.join(os.tmpdir(), "studio-evidence-")));
const host = path.resolve(process.argv[3] || path.join(__dirname, "bin/Release/net10.0/ElsaScript.Studio.dll"));
const temp = fs.mkdtempSync(path.join(os.tmpdir(), "studio-host-"));

// A separate shell lets the same journeys exercise current Studio with the released CLI.
async function serve(options, test, { executable = false } = {}) {
  const shell = process.env.ELSASCRIPT_PLAYGROUND;
  if (!shell || !executable) return runHost(host, options, executable, test);
  return runHost(host, options, true, backend =>
    runHost(path.resolve(shell), [backend], true, async url => {
      const files = new URL("/innovation/files", url);
      assert.equal((await fetch(files)).status, 403);
      assert.equal((await fetch(files, { headers: { "X-ElsaScript": "1", Origin: backend } })).status, 403);
      assert.equal((await fetch(files, { headers: { "X-ElsaScript": "1" } })).status, 200);
      await test(url);
    }));
}

async function runHost(program, options, executable, test) {
  const child = spawn(executable ? program : "dotnet", executable ? options : [program, ...options], { cwd: temp, stdio: ["ignore", "pipe", "inherit"] });
  const exited = once(child, "exit");
  try {
    let output = "";
    const url = await new Promise((resolve, reject) => {
      const timer = setTimeout(() => reject(new Error("Studio startup timed out: " + output)), executable ? 90000 : 30000);
      child.stdout.on("data", chunk => {
        output += chunk;
        const match = output.match(/(?:ElsaScript Studio |"url":")(http:\/\/127\.0\.0\.1:\d+\/elsascript)/);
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
const options = ["--host", folder, "--write"];
module.exports = async function verify(suite, { fixtures = true } = {}) {
  if (fixtures) fs.cpSync(path.resolve(__dirname, "../Demo/Connected"), folder, { recursive: true });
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
    const overflow = await page.locator(".es-workspace:visible, .es-run-list:visible").evaluate(el => el.scrollWidth - el.clientWidth);
    assert.ok(overflow <= 1, name + " overflows by " + overflow);
    console.log("Captured", name);
  }
  try {
    await suite({serve, visit, capture, folder, options, temp});
    assert.deepEqual(errors, []);
  } finally { await browser.close(); fs.rmSync(temp, {recursive:true,force:true}); }
};
