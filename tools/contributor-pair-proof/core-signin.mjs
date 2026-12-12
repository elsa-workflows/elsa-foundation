import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { createConnection, createServer } from "node:net";
import { chromium } from "playwright";

const { serverUrl, studioUrl, serverAddress, studioAddress, password } =
  JSON.parse(await readFile("/dev/stdin", "utf8"));
const allowed = new Set([new URL(serverUrl).origin, new URL(studioUrl).origin]);
let browser;
let context;
let stage = "launch";
let page;
const bootstrap = [];
const definitionResponses = [];
const apiResponses = [];
const failedRequests = [];
const pageErrors = [];
let headingSeen = false;
const listeners = [];

async function waitReady(address, path, check) {
  const deadline = Date.now() + 150_000;
  while (Date.now() < deadline) {
    try {
      const response = await fetch(`http://${address}:8080${path}`, { signal: AbortSignal.timeout(3_000) });
      if (response.ok && check(await response.json())) return;
    } catch { /* Startup may still be in progress. */ }
    await new Promise(resolve => setTimeout(resolve, 500));
  }
  throw new Error("Disposable Core pair did not become ready");
}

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

try {
  stage = "server-ready";
  await waitReady(serverAddress, "/health/ready", value => value.status === "ready");
  stage = "studio-ready";
  await waitReady(studioAddress, "/_elsa/studio/modules", value => Array.isArray(value.modules));
  stage = "loopback-relays";
  await relay(serverUrl, serverAddress);
  await relay(studioUrl, studioAddress);
  browser = await chromium.launch({ headless: true });
  context = await browser.newContext({ serviceWorkers: "block", viewport: { width: 1440, height: 1000 } });
  await context.route("**/*", route => allowed.has(new URL(route.request().url()).origin)
    ? route.continue() : route.abort());
  await context.routeWebSocket("**/*", socket => {
    const url = new URL(socket.url());
    const origin = `${url.protocol === "wss:" ? "https:" : "http:"}//${url.host}`;
    if (allowed.has(origin)) socket.connectToServer();
    else socket.close();
  });
  page = await context.newPage();
  page.setDefaultTimeout(45_000);
  page.on("pageerror", error => pageErrors.push(error.name || "Error"));
  page.on("requestfailed", request => {
    const url = new URL(request.url());
    if (allowed.has(url.origin)) failedRequests.push(url.pathname);
  });

  page.on("response", response => {
    const url = new URL(response.url());
    if (url.origin === new URL(serverUrl).origin && url.pathname === "/_elsa/identity/bootstrap") {
      bootstrap.push(response.status());
    }
    if (url.pathname.includes("/workflows/definitions") && response.request().method() === "GET") {
      definitionResponses.push({ origin: url.origin === new URL(serverUrl).origin ? "server"
        : url.origin === new URL(studioUrl).origin ? "studio" : "other",
      path: url.pathname, status: response.status() });
    }
    if (url.origin === new URL(serverUrl).origin &&
        (url.pathname === "/capabilities" || url.pathname.startsWith("/design/"))) {
      apiResponses.push({ path: url.pathname, status: response.status() });
    }
  });

  stage = "studio-navigation";
  await page.goto(`${studioUrl}/workflows/definitions`, { waitUntil: "domcontentloaded" });
  const form = page.locator('form[action="/_elsa/identity/login"]');
  stage = "login-form";
  await form.waitFor({ state: "visible" });
  await form.getByLabel(/username/i).fill("admin");
  await form.getByLabel(/password/i).fill(password);
  const definitionsResponse = page.waitForResponse(response => {
    const url = new URL(response.url());
    return url.origin === new URL(serverUrl).origin
      && url.pathname.startsWith("/design/workflows/definitions")
      && response.request().method() === "GET" && response.status() === 200;
  }).then(response => ({ response }), error => ({ error }));
  stage = "login-submit";
  await form.getByRole("button", { name: /sign in/i }).click();
  stage = "studio-return";
  await page.waitForURL(url => url.origin === new URL(studioUrl).origin);
  stage = "workflow-list";
  await page.getByRole("heading", { name: /^(Workflow )?definitions$/i }).waitFor({ state: "visible" });
  headingSeen = true;
  const listAttempt = await definitionsResponse;
  if (listAttempt.error) throw listAttempt.error;
  const listResponse = listAttempt.response;
  const list = await listResponse.json();
  assert(Array.isArray(list.items), "Definitions list returned no items array");
  stage = "authenticated-session";
  const sessionResponse = await context.request.get(`${serverUrl}/_elsa/identity/session`);
  assert.equal(sessionResponse.status(), 200);
  const session = await sessionResponse.json();
  assert.equal(session.status, "authenticated");
  assert(bootstrap.includes(200), `Studio did not receive a successful identity bootstrap: ${bootstrap}`);
  assert.equal(new URL(page.url()).origin, new URL(studioUrl).origin);
  assert.equal(await page.evaluate(() => window.isSecureContext), true);
  console.log(JSON.stringify({ result: "authenticated-workflow-definitions", bootstrapStatus: 200,
    loginFormSeen: true, sessionStatus: session.status, definitionsListStatus: listResponse.status(),
    definitionsListPath: new URL(listResponse.url()).pathname, definitionsListItemCount: list.items.length,
    studioOriginAfterLogin: true, secureContext: true }));
} catch (error) {
  const kind = ["TimeoutError", "AssertionError", "Error"].includes(error?.name) ? error.name : "Error";
  const unableToSignIn = await page?.getByRole("alert").getByText("Unable to sign in", { exact: true })
    .isVisible().catch(() => false) ?? false;
  const currentPath = page ? new URL(page.url()).pathname : "";
  const location = ["/workflows/definitions", "/_elsa/identity/login"].includes(currentPath)
    ? currentPath : "other";
  const headings = page ? (await page.getByRole("heading").allTextContents().catch(() => []))
    .map(value => value.trim().slice(0, 100)).slice(0, 8) : [];
  const alerts = page ? (await page.getByRole("alert").allTextContents().catch(() => []))
    .map(value => value.trim().slice(0, 140)).slice(0, 5) : [];
  const session = context ? await context.request.get(`${serverUrl}/_elsa/identity/session`)
    .then(async response => {
      const state = (await response.json()).status;
      return { code: response.status(), state: ["authenticated", "anonymous"].includes(state) ? state : "other" };
    })
    .catch(() => ({ code: 0, state: "unknown" })) : { code: 0, state: "unknown" };
  const modules = context ? await context.request.get(`${studioUrl}/_elsa/studio/modules`)
    .then(async response => ({ code: response.status(),
      workflows: response.ok() && (await response.json()).modules?.some(module => module.id === "Elsa.Studio.Workflows") === true }),
      () => ({ code: 0, workflows: false })).catch(() => ({ code: 0, workflows: false }))
    : { code: 0, workflows: false };
  console.log(JSON.stringify({ result: "failed", stage, errorType: kind, unableToSignIn,
    location, headingSeen, headings, alerts, session, modules, pageErrors: pageErrors.slice(0, 5),
    apiResponses: apiResponses.slice(0, 20), failedRequests: failedRequests.slice(0, 10),
    bootstrapStatuses: bootstrap, definitionResponses: definitionResponses.slice(0, 10) }));
  process.exitCode = 1;
} finally {
  try {
    await browser?.close();
  } finally {
    for (const listener of listeners) listener.close();
  }
}
