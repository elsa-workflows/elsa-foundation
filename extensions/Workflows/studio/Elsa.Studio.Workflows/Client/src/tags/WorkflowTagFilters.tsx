import type { ReactNode } from "react";
import { StudioButton, StudioCheckboxField, StudioField } from "@elsa-workflows/studio-ui";
import type { WorkflowTag, WorkflowTagFilter } from "../definitions/workflowOrganizationApi";
import { comparesTagValues } from "../definitions/workflowDefinitionBrowseLocation";
import "./workflowTags.css";

/** The server reads at most this many conditions. */
const conditionLimit = 16;
/** And at most this many values in one of them. */
const valueLimit = 32;
const operatorLabels: Record<WorkflowTagFilter["operator"], string> = {
  exists: "Has the tag", missing: "Doesn't have the tag", any: "Has any of the values", all: "Has all of the values", none: "Has none of the values"
};
const operatorsOf = (tag?: WorkflowTag): WorkflowTagFilter["operator"][] =>
  tag?.mode !== "controlled" ? ["exists", "missing"] : tag.cardinality === "multiple" ? ["exists", "missing", "any", "all", "none"] : ["exists", "missing", "any", "none"];
const retired = (item: { name: string; deprecated?: boolean }) => `${item.name}${item.deprecated ? " (retired)" : ""}`;

/** Conditions on tags, all of which a workflow must meet. The children stand beside the button that adds one. */
export function WorkflowTagFilters({ tags, filters, onChange, children }: { tags: readonly WorkflowTag[]; filters: readonly WorkflowTagFilter[]; onChange(filters: WorkflowTagFilter[]): void; children?: ReactNode }) {
  const replace = (index: number, next?: WorkflowTagFilter) => onChange(filters.flatMap((filter, position) => position !== index ? [filter] : next ? [next] : []));
  return <div className="wf-tag-filters" role="group" aria-label="Tag conditions">
    {filters.map((filter, index) => {
      const tag = tags.find(item => item.id === filter.tagId);
      const operators = operatorsOf(tag);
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
            {operators.includes(filter.operator) ? null : <option value={filter.operator} disabled>{operatorLabels[filter.operator]}</option>}
            {operators.map(operator => <option key={operator} value={operator}>{operatorLabels[operator]}</option>)}
          </select>
        </StudioField>
        {comparesTagValues(filter.operator) ? tag?.values.map(value => <StudioCheckboxField key={value.id} label={retired(value)} checked={valueIds.includes(value.id)}
          disabled={valueIds.length >= valueLimit && !valueIds.includes(value.id)}
          onChange={checked => replace(index, { ...filter, valueIds: checked ? [...valueIds, value.id] : valueIds.filter(id => id !== value.id) })} />) : null}
        {comparesTagValues(filter.operator) && valueIds.length === 0 ? <small>Choose a value to apply this condition.</small> : null}
        <StudioButton variant="ghost" onClick={() => replace(index)}>Remove condition</StudioButton>
      </div>;
    })}
    <div className="wf-tag-filter">
      {tags.length > 0 ? <StudioButton disabled={filters.length >= conditionLimit} onClick={() => onChange([...filters, { tagId: tags[0].id, operator: "exists" }])}>Add tag condition</StudioButton> : null}
      {children}
    </div>
  </div>;
}
