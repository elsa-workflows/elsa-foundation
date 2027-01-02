import { useEffect, useState } from "react";
import { useMay, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { capabilityIds, hasCapabilityLink } from "../shared/capabilities";
import { workflowPermissions } from "../shared/workflowPermissions";

export function useActivityInspection(context: StudioEndpointContext, link = "activity-inspection") {
  const allowed = useMay()(workflowPermissions.read);
  const [available, setAvailable] = useState<StudioEndpointContext>();
  useEffect(() => {
    let current = true;
    setAvailable(undefined);
    if (allowed) void hasCapabilityLink(context, capabilityIds.workflowDesign, link)
      .then(supported => { if (current && supported) setAvailable(context); }, () => {});
    return () => { current = false; };
  }, [context, allowed, link]);
  return allowed && available === context;
}
