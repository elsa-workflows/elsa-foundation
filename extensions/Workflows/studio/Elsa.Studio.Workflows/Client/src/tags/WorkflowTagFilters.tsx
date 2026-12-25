import { StudioButton, StudioCheckboxField, StudioField } from "@elsa-workflows/studio-ui";
import type { WorkflowTag, WorkflowTagFilter } from "../definitions/workflowOrganizationApi";
import { comparesTagValues } from "../definitions/workflowDefinitionBrowseLocation";
import "./workflowTags.css";

/** The server reads at most this many conditions. */
const conditionLimit = 16;
const retired = (item: { name: string; deprecated?: boolean }) => `${item.name}${item.deprecated ? " (retired)" : ""}`;

/** Conditions on tags, all of which a workflow must meet. */
export function WorkflowTagFilters({ tags, filters, onChange }: { tags: readonly WorkflowTag[]; filters: readonly WorkflowTagFilter[]; onChange(filters: WorkflowTagFilter[]): void }) {
  const replace = (index: number, next?: WorkflowTagFilter) => onChange(filters.flatMap((filter, position) => position !== index ? [filter] : next ? [next] : []));
  return <div className="wf-tag-filters" role="group" aria-label="Tag conditions">
    {filters.map((filter, index) => {
      const tag = tags.find(item => item.id === filter.tagId);
      const valueIds = filter.valueIds ?? [];
      return <div className="wf-tag-filter" key={index} role="group" aria-label={`Tag condition ${index + 1}`}>
        <StudioField label="Tag">
          <select value={filter.tagId} onChange={event => replace(index, { tagId: event.target.value, operator: "exists" })}>
            {tag ? null : <option value={filter.tagId}>Unavailable tag</option>}
            {tags.map(item => <option key={item.id} value={item.id}>{retired(item)}</option>)}
          </select>
        </StudioField>
        <StudioField label="Condition">
          <select value={filter.operator} onChange={event => {
            const operator = event.target.value as WorkflowTagFilter["operator"];
            replace(index, { tagId: filter.tagId, operator, ...(comparesTagValues(operator) ? { valueIds } : {}) });
          }}>
            <option value="exists">Has the tag</option>
            <option value="missing">Doesn't have the tag</option>
            {tag?.mode === "controlled" ? <>
              <option value="any">Has any of the values</option>
              {tag.cardinality === "multiple" ? <option value="all">Has all of the values</option> : null}
              <option value="none">Has none of the values</option>
            </> : null}
          </select>
        </StudioField>
        {comparesTagValues(filter.operator) && valueIds.length === 0 ? <small>Choose a value to apply this condition.</small> : null}
        {comparesTagValues(filter.operator) ? tag?.values.map(value => <StudioCheckboxField key={value.id} label={retired(value)} checked={valueIds.includes(value.id)}
          onChange={checked => replace(index, { ...filter, valueIds: checked ? [...valueIds, value.id] : valueIds.filter(id => id !== value.id) })} />) : null}
        <StudioButton variant="ghost" onClick={() => replace(index)}>Remove condition</StudioButton>
      </div>;
    })}
    {tags.length > 0 ? <StudioButton disabled={filters.length >= conditionLimit} onClick={() => onChange([...filters, { tagId: tags[0].id, operator: "exists" }])}>Add tag condition</StudioButton> : null}
  </div>;
}
