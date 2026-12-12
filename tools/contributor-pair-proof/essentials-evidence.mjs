import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { createConnection, createServer } from "node:net";
import { join } from "node:path";
import { chromium } from "playwright";

const [server, studio, serverAddress, studioAddress, output] = process.argv.slice(2);
const { password, triggers } = JSON.parse(await readFile("/dev/stdin", "utf8"));
const origins = new Set([server, studio]);
const hosts = new Set([new URL(server).host, new URL(studio).host]);
const listeners = [];

async function relay(origin, address) {
  const { hostname, port } = new URL(origin);
  assert.equal(hostname, "127.0.0.1");
  const listener = createServer(client => {
    const backend = createConnection({ host: address, port: 8080 });
    client.on("error", () => backend.destroy());
    client.on("close", () => backend.destroy());
    backend.on("error", () => client.destroy());
    client.pipe(backend).pipe(client);
  });
  await new Promise((resolve, reject) => {
    listener.once("error", reject);
    listener.listen(Number(port), hostname, resolve);
  });
  listeners.push(listener);
}

let browser;
try {
  // Loopback gives the browser one trustworthy site and distinct origins for the two apps.
  await relay(server, serverAddress);
  await relay(studio, studioAddress);
  browser = await chromium.launch();
  const context = await browser.newContext({ serviceWorkers: "block", viewport: { width: 1440, height: 1000 } });
  await context.route("**/*", route => origins.has(new URL(route.request().url()).origin) ? route.continue() : route.abort());
  await context.routeWebSocket("**/*", socket => {
    if (hosts.has(new URL(socket.url()).host)) socket.connectToServer();
    else return socket.close();
  });
  const page = await context.newPage();
  page.setDefaultTimeout(20_000);
  await page.goto(`${studio}/workflows/definitions`);
  const form = page.locator('form[action="/_elsa/identity/login"]');
  await form.getByLabel(/username/i).fill("admin");
  await form.getByLabel(/password/i).fill(password);
  await form.getByRole("button", { name: /sign in/i }).click();
  await page.getByRole("heading", { name: "Workflow definitions", exact: true }).waitFor();
  assert.equal(await page.evaluate(() => window.isSecureContext), true);

  for (const [kind, receipt] of Object.entries(triggers)) {
    await page.goto(`${studio}/workflows/instances/${encodeURIComponent(receipt.executionId)}`);
    await page.getByRole("heading", { name: `Run · ${receipt.output}`, exact: true }).waitFor();
    const header = page.getByRole("group", { name: "Run workspace actions", exact: true });
    await header.getByText(/^Completed(?: · .+)?$/).waitFor();
    assert.equal(new URL(page.url()).origin, studio);
    await page.screenshot({ path: join(output, `${kind}-completed.png`), animations: "disabled" });
  }
} finally {
  try {
    await browser?.close();
  } finally {
    for (const listener of listeners) listener.close();
  }
}
