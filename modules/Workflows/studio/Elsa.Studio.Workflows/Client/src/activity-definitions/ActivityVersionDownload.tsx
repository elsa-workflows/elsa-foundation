import { useMutation, useQuery } from "@tanstack/react-query";
import { StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { activityDesignKeys, exportActivityDefinitionVersion, isActivityVersionExportAvailable } from "./activityDesignApi";
import { downloadJsonText } from "../workflow-model/workflowSerialization";
import { notifySuccess } from "../shared/notifications";

/** Saves a reusable activity version, with the ones it uses, as a JSON activity catalog another host loads. */
export function ActivityVersionDownload({ context, versionId }: { context: StudioEndpointContext; versionId: string }) {
  const available = useQuery({
    queryKey: activityDesignKeys.versionExport,
    queryFn: () => isActivityVersionExportAvailable(context),
    retry: false
  });
  const download = useMutation({
    mutationFn: async () => {
      const fileName = `${versionId.replace(/[^\w.-]+/g, "-")}.json`;
      downloadJsonText(await exportActivityDefinitionVersion(context, versionId), fileName);
      return fileName;
    }
  });
  const start = () => {
    if (!download.isPending) download.mutate(undefined, { onSuccess: fileName => notifySuccess(`Downloaded ${fileName}`) });
  };

  if (!available.data) return null;
  return <>
    <button type="button" aria-disabled={download.isPending || undefined} onClick={start}>Download for another host</button>
    {download.error ? <div className="ad-inline-error" role="alert">Nothing was downloaded. {downloadErrorCopy(download.error)}</div> : null}
  </>;
}

/** A refusal comes with the server's reason. Any other failure has only technical text. */
function downloadErrorCopy(error: Error) {
  return error instanceof StudioHttpError && error.status < 500
    ? error.message
    : "The server did not answer as expected. Try again.";
}
