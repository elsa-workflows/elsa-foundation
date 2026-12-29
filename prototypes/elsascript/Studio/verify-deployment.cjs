const { expect } = require("@playwright/test");
const fs = require("node:fs");
const path = require("node:path");
const { execFileSync } = require("node:child_process");
const verify = require("./connected-host.cjs");

verify(async ({serve,visit,capture,temp})=>{
  const folder=path.join(temp,"Deployed");
  fs.mkdirSync(folder);
  const proof=path.resolve(process.argv[4]);
  const host=path.join(path.dirname(path.resolve(process.argv[3])),"ElsaScript.InvoiceHost.dll");
  execFileSync("dotnet",[host,"deploy",path.join(folder,".elsa-runtime"),
    path.join(proof,"release.elsabundle"),fs.readFileSync(path.join(proof,"sha256.txt"),"utf8").trim()],
    {timeout:90000});
  const button=(p,name)=>p.getByRole("button",{name,exact:true});
  await serve(["--host",folder],async url=>{
    const p=await visit(url,1400,"light");
    await expect(p.getByText("Open Publications to inspect or run the installed workflows.")).toBeVisible();
    await button(p,"Publications").click();
    const choose=p.getByLabel("Published workflow",{exact:true});
    await expect(choose.locator("option")).toHaveCount(3);
    await choose.selectOption("elsa.release-framework");
    const dialog=p.getByRole("dialog");
    await expect(dialog).toContainText("Pinned v1.2.0");
    await expect(dialog).toContainText("Retained only");
    await capture(p,"retained");
    await choose.selectOption("elsa.release-server");
    await expect(dialog).toContainText("Pinned v1.3.0");
    await button(dialog,"Run published").click();
    await expect(p.locator(".es-history")).toContainText("Qualify Elsa Server",{timeout:20000});
    await button(p,"Approve").click();
    await expect(p.getByLabel("Workflow result")).toContainText('["Linux","macOS"]',{timeout:60000});
    const child=p.getByRole("button",{name:/^Open child/});
    await expect(child).toContainText("v1.3.0");
    await child.click();
    await expect(child).toContainText("release.policy");
    await capture(p,"deployed-child");
    await child.click();
    await expect(p.getByLabel("Workflow result")).toContainText("preview");
    await capture(p,"deployed-policy");
    await p.close();
  });
  console.log("PASS  no source files, only selected roots exposed, installed caller, retained check and shared C# policy");
}).catch(e=>{console.error(e);process.exitCode=1;});
