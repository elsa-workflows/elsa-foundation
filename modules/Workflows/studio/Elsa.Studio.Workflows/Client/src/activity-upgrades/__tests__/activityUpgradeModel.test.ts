import { expect, it } from "vitest";
import { createActivityUpgradeReceiptId } from "../activityUpgradeModel";

it("derives the same receipt id as the server", async () => {
  await expect(createActivityUpgradeReceiptId("plan-1", "operation-1")).resolves.toBe(
    "activity-upgrade-receipt-df14e157bd36347a6267271b83a3eaeb230372a4d15913957859efb8f8343ddf"
  );
});
