export const upgradesPath = "/workflows/activity-definitions/upgrades";
export const upgradePlanPath = (planId: string) => `${upgradesPath}?plan=${encodeURIComponent(planId)}`;

/** Opens the page with an activity, and optionally its versions, already chosen. */
export function newUpgradePath(definitionId: string, fromVersionId?: string | null, toVersionId?: string | null) {
  const parameters = new URLSearchParams({ definition: definitionId });
  if (fromVersionId) parameters.set("fromVersion", fromVersionId);
  if (toVersionId) parameters.set("toVersion", toVersionId);
  return `${upgradesPath}?${parameters}`;
}
