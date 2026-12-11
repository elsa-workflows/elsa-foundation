import type { APIResponse } from "@playwright/test";

export const maxShedWaitMilliseconds: number;
export const shedRetryBudgetMilliseconds: number;
export function executeWorkflow<T>(
  post: (path: string, data: unknown) => Promise<APIResponse>,
  path: string,
  data: unknown,
  options?: { sleep?: (milliseconds: number) => Promise<void>; now?: () => number; budgetMilliseconds?: number }): Promise<T>;
