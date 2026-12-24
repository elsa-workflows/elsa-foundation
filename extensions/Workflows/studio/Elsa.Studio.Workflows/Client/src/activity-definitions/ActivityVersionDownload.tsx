import { useMutation, useQuery } from "@tanstack/react-query";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { activityDesignKeys, exportActivityDefinitionVersion, isActivityVersionExportAvailable } from "./activityDesignApi";
import { downloadJson } from "../workflow-model/workflowSerialization";

/** Saves a reusable activity version, with the ones it uses, as a JSON activity catalog another host loads. */
export function ActivityVersionDownload({ context, versionId }: { context: StudioEndpointContext; versionId: string }) {
  const available = useQuery({
    queryKey: activityDesignKeys.versionExport,
    queryFn: () => isActivityVersionExportAvailable(context),
    retry: false
  });
  const download = useMutation({
    mutationFn: async () => downloadJson(
      await exportActivityDefinitionVersion(context, versionId),
      `${versionId.replace(/[^\w.-]+/g, "-")}.json`)
  });

  if (!available.data) return null;
  return <>
    <button type="button" disabled={download.isPending} onClick={() => download.mutate()}>Download for another host</button>
    {download.error ? <div className="ad-inline-error" role="alert">{download.error.message}</div> : null}
  </>;
}
