import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { getExecutable, getExecutableInputSources } from "../../runs/runtimeApi";
import { findPublishedHttpEndpoint, publishedHttpEndpointInputsUnavailableMessage } from "./httpTestRequest";

export async function loadPublishedHttpEndpoint(
  context: StudioEndpointContext,
  artifactId: string,
  activityId: string,
  startPublication?: { sourceReferenceId: string | null }
) {
  const executable = await getExecutable(context, artifactId, startPublication?.sourceReferenceId);
  const sourceReferenceId = executable.chosenReference?.sourceReferenceId;
  if (!sourceReferenceId || (startPublication?.sourceReferenceId && startPublication.sourceReferenceId !== sourceReferenceId)) {
    throw new Error(publishedHttpEndpointInputsUnavailableMessage);
  }

  const inputs = await getExecutableInputSources(context, artifactId, sourceReferenceId).catch(() => {
    throw new Error(publishedHttpEndpointInputsUnavailableMessage);
  });
  return findPublishedHttpEndpoint(executable, activityId, inputs, !!startPublication);
}
