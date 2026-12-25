import { useEffect, useRef, useState } from "react";
import { StatusChip, StudioButton, StudioDetailPage, StudioField, StudioPageSection, StudioShellBreadcrumbs } from "@elsa-workflows/studio-ui";
import { StudioHttpError, useStudioRouteLocation, useStudioUnsavedChanges, useStudioWorkspaceTitle, useStudioWorkspaceWhenActive, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { createWorkflowTag, getWorkflowTag, listWorkflowTags, updateWorkflowTag, workflowOperationKey, type WorkflowTag, type WorkflowTagInput, type WorkflowTagValue } from "../definitions/workflowOrganizationApi";
import { getDialogs } from "../shared/dialogs";
import { getNotifications } from "../shared/notifications";
import { StudioLink } from "../shared/StudioLink";
import { readTagSearch, workflowTagPath, workflowTagsPath } from "./workflowTagPaths";
import "./workflowTags.css";

type TagDraft = WorkflowTagInput & { values: WorkflowTagValue[] };

const newTag: TagDraft = { name: "", description: "", mode: "marker", cardinality: "single", values: [], deprecated: false };
const maximumValues = 100;

/** Creates a tag, or shows and changes the one with this ID. */
export function WorkflowTagPage({ context, tagId, navigate }: { context: StudioEndpointContext; tagId?: string; navigate(path: string): void }) {
  // Nothing until the server said that the user may manage tags.
  const [loaded, setLoaded] = useState<TagDraft>();
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState("");
  const [revision, setRevision] = useState(0);
  // A whole copy, with the revision the edit started from: a save then fails if somebody else saved in between.
  const [draft, setDraft] = useState<TagDraft>();
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
  const [validated, setValidated] = useState(false);
  const latest = useRef(0);
  const addValueRef = useRef<HTMLButtonElement>(null);
  const whenActive = useStudioWorkspaceWhenActive();
  const address = useStudioRouteLocation();

  const saved = loaded ?? newTag;
  const tag = draft ?? saved;
  const dirty = Boolean(draft);
  const title = tagId ? loaded?.name || "Workflow tag" : "New workflow tag";
  useStudioWorkspaceTitle(title);
  const endProtection = useStudioUnsavedChanges({ dirty, saving, dialogs: getDialogs(), subject: "tag" });

  // Without access there is nothing to show or to save, so nothing may count as unsaved either.
  const forget = () => { setLoaded(undefined); setDraft(undefined); };
  useEffect(() => {
    const request = ++latest.current;
    setLoading(true);
    void (async () => {
      try {
        const canManage = (await listWorkflowTags(context)).permissions?.canManageTags === true;
        const tag = canManage && tagId ? await getWorkflowTag(context, tagId) : newTag;
        if (request !== latest.current) return;
        if (canManage) { setLoaded(tag); setLoadError(""); }
        else { forget(); setLoadError("You don't have permission to manage tags."); }
      } catch (failure) {
        if (request !== latest.current) return;
        const status = failure instanceof StudioHttpError ? failure.status : undefined;
        if (status === 401 || status === 403 || status === 404) forget();
        setLoadError(status === 404 ? "This tag doesn't exist." : failure instanceof Error ? failure.message : "Check your access and try again.");
      } finally {
        if (request === latest.current) setLoading(false);
      }
    })();
    return () => { latest.current++; };
  }, [context, tagId, revision]);

  const change = (changes: Partial<TagDraft>) => {
    const next = { ...tag, ...changes };
    setDraft(JSON.stringify(next) === JSON.stringify(saved) ? undefined : next);
  };
  const changeValue = (id: string, changes: Partial<WorkflowTagValue>) =>
    change({ values: tag.values.map(value => value.id === id ? { ...value, ...changes } : value) });
  const isSaved = (value: WorkflowTagValue) => saved.values.some(item => item.id === value.id);
  const removeValue = (id: string) => {
    change({ values: tag.values.filter(value => value.id !== id) });
    addValueRef.current?.focus();
  };
  const discard = () => { setDraft(undefined); setError(""); setValidated(false); };

  const invalid = !tag.name.trim() || tag.values.some(value => !value.name.trim()) ? "Fill in the missing names."
    : tag.mode === "controlled" && tag.values.length === 0 ? "Add at least one value." : undefined;

  async function save() {
    setValidated(true);
    setError("");
    if (invalid) return;
    setSaving(true);
    // The server gives new values their ID.
    const input = { ...tag, name: tag.name.trim(), values: tag.values.map(value => isSaved(value) ? value : { ...value, id: "" }) };
    try {
      const result = tagId ? await updateWorkflowTag(context, tagId, input) : await createWorkflowTag(context, input);
      if (!tagId) endProtection();
      // A load that began before the save would bring the old values back.
      latest.current++;
      setLoading(false);
      setLoaded(result);
      discard();
      whenActive(() => {
        getNotifications().notify({ level: "success", title: `Saved tag ${result.name}` });
        // Without the search of the list, which could hide the new tag on return.
        if (!tagId) navigate(workflowTagPath(result.id));
      });
    } catch (failure) {
      const current = tagId && failure instanceof StudioHttpError && failure.status === 409
        ? await getWorkflowTag(context, tagId).catch(() => undefined) : undefined;
      if (current && current.revision !== tag.revision) {
        setLoaded(current);
        setError("Somebody else changed this tag. Discard your changes to see theirs.");
      } else setError(`The tag was not saved. ${failure instanceof Error ? failure.message : "Try again."}`);
    } finally {
      setSaving(false);
    }
  }

  const breadcrumbs = <StudioShellBreadcrumbs items={[{ href: "/workflows/definitions", label: "Definitions" }, { href: workflowTagsPath(readTagSearch(address.search)), label: "Workflow tags" }]}
    current={title} renderLink={item => <StudioLink href={item.href} navigateToStudioPath={navigate}>{item.label}</StudioLink>} />;

  const nameError = (name: string) => validated && !name.trim() ? "Enter a name." : undefined;
  return <StudioDetailPage title={title} subject="tag" breadcrumbs={breadcrumbs}
    description={tagId ? undefined : "A reusable label or classification for workflows."}
    status={tagId && loaded ? <StatusChip tone={saved.deprecated ? "neutral" : "success"}>{saved.deprecated ? "Retired" : "Active"}</StatusChip> : undefined}
    loading={loading} error={loadError} onRefresh={tagId || loadError ? () => setRevision(value => value + 1) : undefined}
    save={{ dirty, saving, error: validated && invalid || error, onSave: save, onDiscard: discard }}>
    {loaded ? <>
      <StudioPageSection title="Details">
        <StudioField label="Name" error={nameError(tag.name)}>
          <input maxLength={200} value={tag.name} onChange={event => change({ name: event.target.value })} />
        </StudioField>
        <StudioField label="Description">
          <textarea maxLength={1000} rows={3} value={tag.description ?? ""} onChange={event => change({ description: event.target.value })} />
        </StudioField>
        <StudioField label="Kind" disabled={Boolean(tagId)} description={tagId ? "The kind can't change after the tag is created." : undefined}>
          <select value={tag.mode} onChange={event => change({ mode: event.target.value as WorkflowTag["mode"], cardinality: "single", values: [] })}>
            <option value="marker">Simple label</option>
            <option value="controlled">Controlled values</option>
          </select>
        </StudioField>
        {tag.mode === "controlled" ? <StudioField label="Values allowed" disabled={Boolean(tagId)}>
          <select value={tag.cardinality} onChange={event => change({ cardinality: event.target.value as WorkflowTag["cardinality"] })}>
            <option value="single">One value per workflow</option>
            <option value="multiple">Several values per workflow</option>
          </select>
        </StudioField> : null}
      </StudioPageSection>
      {tag.mode === "controlled" ? <StudioPageSection title="Values" description="The values people can choose from when they add this tag to a workflow."
        actions={<StudioButton ref={addValueRef} disabled={tag.values.length >= maximumValues}
          onClick={() => change({ values: [...tag.values, { id: workflowOperationKey(), name: "", deprecated: false }] })}>Add value</StudioButton>}>
        {tag.values.length === 0 ? <p>This tag has no values yet.</p> : <ul className="wf-tag-values">
          {tag.values.map((value, index) => <li key={value.id}>
            <StudioField label={`Value ${index + 1}`} error={nameError(value.name)}>
              <input maxLength={200} value={value.name} autoFocus={!isSaved(value)} onChange={event => changeValue(value.id, { name: event.target.value })} />
            </StudioField>
            {isSaved(value)
              ? <label><input type="checkbox" aria-label={`Retire ${value.name}`} checked={value.deprecated ?? false} onChange={event => changeValue(value.id, { deprecated: event.target.checked })} />Retired</label>
              : <StudioButton aria-label={`Remove value ${index + 1}`} onClick={() => removeValue(value.id)}>Remove</StudioButton>}
          </li>)}
        </ul>}
      </StudioPageSection> : null}
      {tagId ? <StudioPageSection title="Availability" description="Retired tags and values stay on the workflows that have them and in filters. They can't be added to other workflows.">
        <StudioField label="Retire this tag">
          <input type="checkbox" checked={tag.deprecated ?? false} onChange={event => change({ deprecated: event.target.checked })} />
        </StudioField>
      </StudioPageSection> : null}
    </> : null}
  </StudioDetailPage>;
}
