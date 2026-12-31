const { expect } = require("@playwright/test");
const fs = require("node:fs");
const path = require("node:path");
const verify = require("./connected-host.cjs");

verify(async ({serve, visit, capture, folder, options}) => {
  const script = path.join(folder, "Release.elsa");
  const original = fs.readFileSync(script, "utf8");
  fs.writeFileSync(path.join(folder, "Reviews.elsa"), `import { requestApproval } from "HumanTasks"
@id("example.reviews")
workflow Reviews() {
    const { policy, finance } = parallel {
        policy: requestApproval({title: "Policy review", assignee: "manager"}),
        finance: requestApproval({title: "Finance review", assignee: "manager"})
    }
    return policy.action + "/" + finance.action
}
`);
  let run;
  const button = (p, name) => p.getByRole("button", {name, exact:true});
  const step = (p, name) => p.locator(".es-history-step").filter({hasText:name});
  const selected = p => p.getByLabel("Workflow run", {exact:true});
  const published = async p => {
    await p.getByLabel("Workflow file").selectOption("Release.elsa");
    await expect(button(p, "Publish and run")).toBeEnabled();
    await expect(p.getByLabel("Entry point")).toHaveCount(0);
  };
  await serve(options, async url => {
    const p = await visit(url, 1440, "light");
    await published(p);
    await button(p,"Studio canvas").click();
    await expect(p.locator(".es-card").filter({hasText:"CheckPlatforms"}).first()).toBeVisible();
    await capture(p, "release-editor");
    await button(p,"Publish and run").click();
    await expect(button(p,"Approve")).toBeVisible();
    run = await selected(p).inputValue();
    await expect(step(p,"review · requestApproval")).toContainText("Waiting");
    await expect(step(p,"checks · CheckPlatforms")).toContainText("Running");
    await expect(step(p,"Linux")).toContainText("Waiting");
    await expect(step(p,"Windows")).toContainText("Passed", {timeout:30000});
    await expect(step(p,"macOS")).toContainText("Waiting");
    await expect(step(p,"qualify")).toHaveCount(3);
    await step(p,"Windows").focus();
    await p.keyboard.press("Enter");
    await expect(p.locator(".es-pinned [data-call]")).toHaveText("qualify");
    await expect(step(p,"Windows")).toHaveAttribute("aria-pressed","true");
    await capture(p,"release-review");
    await p.close();
  });
  fs.writeFileSync(script,original.replace("Ready for release","CHANGED"));
  await serve(options, async url => {
    const p = await visit(url, 1320, "dark");
    await button(p,"Runs").click();
    await p.locator(".es-open-run").first().click();
    await expect(selected(p)).toHaveValue(run);
    await expect(p.locator(".es-pinned")).toContainText("Ready for release");
    await step(p,"review · requestApproval").click();
    await expect(p.locator(".es-pinned [data-call]")).toHaveText("requestApproval");
    await capture(p,"release-restart");
    await p.setViewportSize({width:390,height:844});
    await step(p,"Linux").click();
    await expect(p.locator(".es-pinned [aria-current]")).toBeInViewport();
    await capture(p,"release-narrow-source");
    await button(p, "Approve").click();
    const result = p.getByLabel("Workflow result");
    await expect(result).toContainText('"checks":["Linux","Windows","macOS"]',{timeout:45000});
    await expect(result).toContainText("Ready for release");
    await expect(step(p,"qualify")).toHaveCount(3);
    await expect(step(p,"qualify").filter({hasText:"Passed"})).toHaveCount(3);
    await p.locator(".es-history h1").scrollIntoViewIfNeeded();
    await capture(p,"release-narrow");
    await p.setViewportSize({width:1320,height:940});
    await step(p,"ReleaseStatus").click();
    await expect(p.locator(".es-pinned [data-call]")).toHaveText("ReleaseStatus");
    await p.locator(".es-history h1").scrollIntoViewIfNeeded();
    await capture(p,"release-finished");

    await button(p,"Back to editor").click();
    await published(p);
    await button(p,"Publish and run").click();
    await expect(button(p,"Approve")).toBeVisible();
    await button(p,"Cancel run").click();
    await button(p,"Keep running").click();
    await button(p,"Cancel run").click();
    await capture(p,"release-confirm");
    await button(p,"Confirm cancellation").click();
    await expect(p.locator(".es-result")).toContainText("Cancelled", {timeout:35000});
    await expect(button(p,"Approve")).toHaveCount(0);
    await expect(step(p,"review · requestApproval")).toContainText("Cancelled");
    await capture(p,"release-cancelled");

    await button(p,"Back to editor").click();
    await p.getByText("Workflow inputs", {exact:true}).click();
    await p.getByLabel("Input JSON").fill('{"version":"FAIL"}');
    await button(p,"Publish and run").click();
    await button(p,"Approve").click();
    await expect(p.locator(".es-result")).toContainText("Faulted", {timeout:45000});
    await expect(step(p,"checks[1], checks[2]")).toHaveCount(1);
    await expect(step(p,"qualify").filter({hasText:"PlatformFailed"})).toHaveCount(2);
    await step(p,"macOS").click();
    await capture(p,"release-failed");
    await p.setViewportSize({width:390,height:844});
    await p.locator(".es-history h1").scrollIntoViewIfNeeded();
    await capture(p,"failure-narrow");
    await p.setViewportSize({width:1320,height:940});
    await button(p,"Back to editor").click();
    await p.getByLabel("Workflow file").selectOption("Reviews.elsa");
    await button(p,"Publish and run").click();
    const picker = p.getByLabel("Review task", {exact:true});
    await expect(picker.locator("option")).toHaveCount(2);
    const finance = await picker.locator("option").filter({hasText:"Finance"}).getAttribute("value");
    await picker.selectOption(finance);
    await capture(p,"two-reviews");
    await button(p,"Reject").click();
    await expect(step(p,"finance · requestApproval")).toContainText("Reject");
    await expect(p.locator(".es-result")).toContainText("Policy review");
    await expect(picker).toHaveCount(0);
    await button(p,"Approve").click();
    await expect(p.locator(".es-result")).toContainText("Approve/Reject");
    await p.close();
  });
  console.log("PASS  release review, nested source, restart, ordered results, cancellation and ordered failures");
}).catch(e => { console.error(e); process.exitCode = 1; });
