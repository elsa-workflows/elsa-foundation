import { setTimeout as delay } from "node:timers/promises";

/** The most one wait may last, and the total the retries may spend, whatever the host asks for. */
export const maxShedWaitMilliseconds = 5_000;
export const shedRetryBudgetMilliseconds = 30_000;

const defaultSleep = milliseconds => delay(milliseconds);

function parseBody(text) {
  try { return text ? JSON.parse(text) : undefined; } catch { return undefined; }
}

function headerSeconds(response) {
  const value = Number(response.headers?.()["retry-after"]);
  return Number.isFinite(value) && value > 0 ? value : undefined;
}

/**
 * Starts a run with `POST .../execute`. The kernel host sheds Execute with 429 and a retry hint when a node is busy;
 * that is intended admission control, so the hint is honoured (body `retryAfterSeconds`, then `Retry-After`, then 1 s,
 * each wait capped) until the budget is spent. Any other non-OK status fails at once.
 * `post(path, data)` sends the request and answers the raw response.
 */
export async function executeWorkflow(post, path, data, options = {}) {
  const sleep = options.sleep ?? defaultSleep;
  const now = options.now ?? Date.now;
  const budget = options.budgetMilliseconds ?? shedRetryBudgetMilliseconds;
  const started = now();
  for (;;) {
    const response = await post(path, data);
    const text = await response.text();
    if (response.ok()) return text ? JSON.parse(text) : undefined;
    const body = parseBody(text);
    const shed = response.status() === 429 && (body?.shed === true || headerSeconds(response) !== undefined);
    if (!shed) throw new Error(`POST ${path}: ${response.status()} ${text}`);
    const hinted = Number(body?.retryAfterSeconds);
    const seconds = Number.isFinite(hinted) && hinted > 0 ? hinted : headerSeconds(response) ?? 1;
    const wait = Math.min(seconds * 1_000, maxShedWaitMilliseconds);
    if (now() - started + wait > budget) {
      throw new Error(`POST ${path}: still shed after ${now() - started} ms of retries (budget ${budget} ms); last response ${response.status()} ${text}`);
    }
    await sleep(wait);
  }
}
