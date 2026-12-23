/* Run the composed Studio host with owned files and a disposable Chrome profile. */
const { chromium, expect } = require("@playwright/test");
const { spawn, execFileSync } = require("node:child_process");
const fs = require("node:fs");
const path = require("node:path");
const os = require("node:os");
const assert = require("node:assert/strict");
const { once } = require("node:events");
const evidence = path.resolve(process.argv[2] || fs.mkdtempSync(path.join(os.tmpdir(), "studio-evidence-")));
const host = path.resolve(process.argv[3] || path.join(__dirname, "bin/Release/net10.0/ElsaScript.Studio.dll"));
const temp = fs.mkdtempSync(path.join(os.tmpdir(), "studio-edit-"));
const folder = path.join(temp, "Workflows");
const artifact = path.join(temp, "application.elsapack");
fs.mkdirSync(evidence, { recursive: true });
fs.cpSync(path.join(__dirname, "../Demo/Workflows"), folder, { recursive: true });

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

async function main() {
  const browser = await chromium.launch(process.env.PW_CHANNEL ? { channel: process.env.PW_CHANNEL } : {});
  const errors = [];
  console.log("Chromium", browser.version());
  async function visit(url, width = 1440, mode = "light") {
    const p = await browser.newPage({ viewport: { width, height: 940 }, colorScheme: mode });
    p.on("pageerror", e => errors.push(e.message));
    p.on("response", r => {
      if (r.status() >= 400 && ![400,409].includes(r.status()) && !r.url().endsWith("/theme-store/capabilities/management"))
        errors.push(r.status() + " " + r.url());
    });
    p.setDefaultTimeout(7500);
    await p.addInitScript(m => localStorage.setItem("elsa-studio-theme-mode", m), mode);
    await p.goto(url);
    await p.locator(".es-map").waitFor();
    await p.locator(".cm-content").first().waitFor();
    return p;
  }
  async function capture(p, name) {
    await p.evaluate(() => document.fonts.ready);
    await p.waitForTimeout(140);
    await p.screenshot({path: path.join(evidence, name + ".png")});
    const overflow = await p.locator(".es-workspace").evaluate(el => el.scrollWidth - el.clientWidth);
    assert.ok(overflow <= 1, name + " overflows by " + overflow);
  }
  try {
    await serve(["--folder", folder, "--write"], async url => {
      const p = await visit(url);
      const button = name => p.getByRole("button", { name, exact: true });
      const timeout = p.getByLabel("Reassign after");
      const source = p.locator(".cm-content").first();
      const choose = p.getByLabel("Workflow file");
      const release = path.join(folder, "Release.elsa");
      const original = fs.readFileSync(release, "utf8");
      await capture(p, "release");
      await timeout.selectOption("48h");
      await expect(source).toContainText("48h");
      await button("Undo edit").click();
      await expect(source).toContainText("24h");
      await timeout.selectOption("12h");
      await button("Save").click();
      await expect(button("Run")).toBeEnabled();
      assert.equal(fs.readFileSync(release,"utf8"), original.replace("24h", "12h"));
      await p.reload();
      await expect(timeout).toHaveValue("12h");
      await capture(p,"reopened");
      await button("Run").click();
      await button("Approve").waitFor();
      await expect(button("Run")).toBeDisabled();
      await expect(p.locator(".es-checks")).toContainText("linux passed");
      const pending = await p.locator(".es-result small").innerText();
      await choose.selectOption("Review.elsa");
      await expect(p.locator(".es-result small")).toHaveText(pending);
      await p.reload();
      await expect(p.locator(".es-result small")).toHaveText(pending);
      await expect(button("Run")).toBeDisabled();
      await capture(p, "approval");
      await button("Approve").click();
      await expect(p.locator(".es-result")).toContainText("approved");
      await choose.selectOption("Dispatch.json");
      await expect(p.locator(".es-map")).toContainText("Schedule delivery");
      await expect(source).toHaveAttribute("contenteditable","false");
      await capture(p, "json");
      await choose.selectOption("OrderDispatch.cs");
      await expect(p.locator(".es-map")).toContainText("Notify warehouse");
      await expect(source).toHaveAttribute("contenteditable","false");
      await capture(p, "code-first");
      console.log("PASS  literal patch, undo, exact save, reload, approval, JSON and C# projections");
      await button("New script").click();
      await p.getByLabel("Workflow ID").waitFor();
      await p.keyboard.press("Escape");
      await expect(button("New script")).toBeFocused();
      await button("New script").press("Enter");
      await p.getByLabel("Workflow ID").fill("demo.greeting");
      await p.getByLabel("Start with").selectOption("greeting");
      await capture(p,"create");
      await button("Create draft").click();
      await expect(source).toContainText("Hello, Elsa!");
      await source.click();
      await p.keyboard.press("ControlOrMeta+End");
      await p.keyboard.insertText("?");
      await expect(p.locator(".es-warning")).toContainText("Expected");
      await capture(p,"diagnostics");
      await expect(button("Run")).toBeDisabled();
      await p.keyboard.press("Backspace");
      await p.locator(".es-map").waitFor();
      await button("Save").click();
      await button("Run").click();
      await expect(p.locator(".es-result")).toContainText("Hello, Elsa!");
      const cli = path.join(path.dirname(host),"elsascript-cli.dll");
      const receipt = execFileSync("python3",[path.join(__dirname,"../demo_release.py"),artifact,folder,cli],{encoding:"utf8"});
      fs.writeFileSync(path.join(evidence,"receipt.json"),receipt);
      assert.equal(JSON.parse(receipt).manifest.workflows.length,4);
      await choose.selectOption("Release.elsa");
      await timeout.selectOption("8h");
      fs.writeFileSync(release,original + "// external change\n");
      await button("Save").click();
      await expect(p.locator(".es-warning")).toContainText("changed on disk");
      await expect(source).toContainText("8h");
      assert.equal(fs.readFileSync(release,"utf8"), original + "// external change\n");
      await capture(p, "conflict");
      await p.close();
      console.log("PASS  cancel, keyboard, create, invalid source, repair, save, run, stale edit");
      for (const [width, mode] of [[1440,"dark"],[390,"light"],[360,"dark"]]) {
        const small = await visit(url,width,mode);
        await capture(small, mode + "-" + width);
        await small.close();
      }
    });
    await serve(["--folder", folder], async url => {
      const p = await visit(url);
      await expect(p.locator(".cm-content").first()).toHaveAttribute("contenteditable","false");
      assert.equal(await p.getByLabel("Reassign after").count(),0);
      assert.equal(await p.getByRole("button",{name:"Save",exact:true}).count(),0);
      const result = await p.request.post(new URL("/innovation/save",url).href, {
        headers: {"X-ElsaScript":"1"}, data:{name:"forbidden.elsa",source:"",revision:null}
      });
      assert.equal(result.status(),400);
      assert.equal(fs.existsSync(path.join(folder,"forbidden.elsa")),false);
      await capture(p,"read-only");
      await p.close();
      console.log("PASS  read-only server and editor");
    });
    await serve(["--package",artifact],async url => {
      const p=await visit(url);
      await p.getByLabel("Workflow file").selectOption("Release.elsa");
      await expect(p.locator(".es-pane").first()).toContainText("elsa.release · 1.0.0");
      await expect(p.locator(".es-time")).toContainText("12h");
      await p.getByRole("button",{name:"Run",exact:true}).click();
      await p.getByRole("button",{name:"Hold",exact:true}).click();
      await expect(p.locator(".es-result")).toContainText("held");
      await capture(p,"package");
      await p.getByLabel("Workflow file").selectOption("demo.greeting.elsa");
      await p.getByRole("button",{name:"Run",exact:true}).click();
      await expect(p.locator(".es-result")).toContainText("Hello, Elsa!");
      await p.close();
      console.log("PASS  offline package, version, hold");
    });
    assert.deepEqual(errors,[]);
  } finally { await browser.close(); fs.rmSync(temp,{recursive:true,force:true}); }
}
main().catch(e=>{ console.error(e); process.exitCode=1; });
