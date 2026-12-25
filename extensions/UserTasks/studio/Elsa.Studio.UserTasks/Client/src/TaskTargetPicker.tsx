import React from "react";
import type { ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { StudioAlert, StudioButton, StudioField } from "@elsa-workflows/studio-ui";
import { useTaskTargets } from "./taskTargets";

export type TaskTarget = { assigneeId: string; groupId: null } | { assigneeId: null; groupId: string };

/** Chooses the one person or group that a task moves to. */
export function TaskTargetPicker({ api, value, onChange, disabled, fieldRef }: {
  api: ElsaStudioModuleApi; value: TaskTarget | null; onChange(target: TaskTarget | null): void; disabled: boolean; fieldRef: React.Ref<HTMLSelectElement>;
}) {
  const { users, groups, moreUsers, moreGroups, error, loading, retry, loadMore } = useTaskTargets(api);
  const selected = value ? value.assigneeId !== null ? `person:${value.assigneeId}` : `group:${value.groupId}` : "";
  const choose = (choice: string) => {
    const id = choice.slice(choice.indexOf(":") + 1);
    onChange(!choice ? null : choice.startsWith("person:") ? { assigneeId: id, groupId: null } : { assigneeId: null, groupId: id });
  };
  return <fieldset className="user-task-reassign-fields" disabled={disabled}>
    <StudioField label="Assign to"><select ref={fieldRef} value={selected} onChange={event => choose(event.target.value)}>
      <option value="">Select a person or group</option>
      <optgroup label="People">{users.map(item => <option key={item.id} value={`person:${item.id}`}>{item.name}</option>)}</optgroup>
      <optgroup label="Groups">{groups.map(item => <option key={item.id} value={`group:${item.id}`}>{item.name}</option>)}</optgroup>
    </select></StudioField>
    {moreUsers || moreGroups ? <StudioButton disabled={loading} onClick={loadMore}>More choices</StudioButton> : null}
    {error ? <StudioAlert tone="danger"><p>{error}</p><StudioButton disabled={loading} onClick={retry}>Retry loading people and groups</StudioButton></StudioAlert> : null}
    {loading && !error ? <p role="status">Loading people and groups…</p> : null}
  </fieldset>;
}
