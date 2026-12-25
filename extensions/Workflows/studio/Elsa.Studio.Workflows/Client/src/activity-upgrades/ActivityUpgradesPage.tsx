import { useReducer } from "react";
import { qualifyStudioBackendPath, useStudioRouteLocation, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { defaultStudioPathNavigation } from "../shared/StudioLink";
import { NewUpgradePage } from "./NewUpgradePage";
import { UpgradePlanPage } from "./UpgradePlanPage";
import { newUpgradePath } from "./upgradePaths";
import "./activityUpgrades.css";

export function ActivityUpgradesPage({ context, navigate = defaultStudioPathNavigation }: {
  context: StudioEndpointContext;
  navigate?(path: string): void;
}) {
  const { searchParams } = useStudioRouteLocation();
  const [, showAddress] = useReducer((count: number) => count + 1, 0);
  const planId = searchParams.get("plan");
  return planId
    ? <UpgradePlanPage key={planId} context={context} planId={planId} navigate={navigate} />
    : <NewUpgradePage context={context} navigate={navigate} choice={{
      definitionId: searchParams.get("definition") ?? "", fromVersionId: searchParams.get("fromVersion"), toVersionId: searchParams.get("toVersion")
    }} onChoose={next => {
      // The address keeps the choice for a reload and for the way back from a plan.
      window.history.replaceState(window.history.state, "", qualifyStudioBackendPath(newUpgradePath(next.definitionId, next.fromVersionId, next.toVersionId)));
      showAddress();
    }} />;
}
