import type { Page } from "@playwright/test";

/** The row of one run in the Runs list. Several runs share a workflow's name, so only the row's menu tells them apart. */
export function runRow(page: Page, workflowExecutionId: string) {
  return page.getByRole("table", { name: "Runs", exact: true }).getByRole("row")
    .filter({ has: page.getByRole("button", { name: `(${workflowExecutionId})` }) });
}
