import { StudioTimestamp } from "@elsa-workflows/studio-ui";
import { isActivityDefinitionTimestamp } from "../shared/workflowFormatting";

/** The date in a row of a list. A sentinel such as `DateTime.MinValue` counts as no date. */
export function ActivityDefinitionListTimestamp({ value }: { value?: string | null }) {
  return <StudioTimestamp value={isActivityDefinitionTimestamp(value) ? value : null} format="short" fallback="—" />;
}
