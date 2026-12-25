import { useStudioRouteLocation, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { defaultStudioPathNavigation } from "../shared/StudioLink";
import { NewUpgradePage } from "./NewUpgradePage";
import { UpgradePlanPage } from "./UpgradePlanPage";
import "./activityUpgrades.css";

export function ActivityUpgradesPage({ context, navigate = defaultStudioPathNavigation }: {
  context: StudioEndpointContext;
  navigate?(path: string): void;
}) {
  const { search, searchParams } = useStudioRouteLocation();
  const planId = searchParams.get("plan");
  return planId
    ? <UpgradePlanPage key={planId} context={context} planId={planId} navigate={navigate} />
    : <NewUpgradePage key={search} context={context} navigate={navigate} initial={{
      definitionId: searchParams.get("definition") ?? "", fromVersionId: searchParams.get("fromVersion"), toVersionId: searchParams.get("toVersion")
    }} />;
}
