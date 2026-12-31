import { useState } from "react";
import { useStudioPagedCollection, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { SkeletonRows, StatusChip, StudioAlert, StudioButton, StudioResultState, StudioTimestamp, StudioVersionHistory } from "@elsa-workflows/studio-ui";
import { formVersions, type TaskForm } from "./taskApi";

/** The published versions of a form, newest first, and what the selected one asks for. */
export function FormVersions({ api, id, latestVersion }: { api: ElsaStudioModuleApi; id: string; latestVersion?: string }) {
  const [selectedId, setSelectedId] = useState<string>();
  const versions = useStudioPagedCollection(["user-task-form-versions", api.backend.baseUrl, id, latestVersion ?? ""], async cursor => {
    const page = await formVersions(api, id, cursor);
    return { ...page, items: page.items.map(version => ({ ...version, id: version.form.version })) };
  });
  const { items, loading, error, paging } = versions;
  if (!items.length && loading) return <SkeletonRows rows={3} label="Loading published versions" />;
  if (!items.length && !error) return <StudioResultState title="No published versions yet" description="Publish the form to use it in workflows." />;
  const selected = items.find(version => version.id === selectedId) ?? items[0];
  return <>
    {error ? <StudioAlert tone="danger"><div className="studio-page-alert">
      <span>The published versions could not be loaded. {error}</span><StudioButton disabled={loading} onClick={() => void versions.onRefresh()}>Try again</StudioButton>
    </div></StudioAlert> : null}
    {items.length ? <StudioVersionHistory label="Published form versions"
      items={items.map(version => ({
        id: version.id, ariaLabel: `Select version ${version.id}`, title: `Version ${version.id}`, subtitle: <StudioTimestamp value={version.createdAt} format="short" />,
        status: version.id === latestVersion ? <StatusChip tone="success">Latest</StatusChip> : undefined
      }))}
      selectedId={selected?.id ?? null} onSelect={setSelectedId}
      detail={selected ? <PublishedForm form={selected.form} latestVersion={latestVersion} /> : null}
      listFooter={paging.onLoadMore ? <StudioButton disabled={paging.loadingMore} onClick={paging.onLoadMore}>{paging.loadingMore ? "Loading…" : "Load more"}</StudioButton> : undefined} /> : null}
  </>;
}

function PublishedForm({ form, latestVersion }: { form: TaskForm; latestVersion?: string }) {
  const isLatest = form.version === latestVersion;
  return <div className="user-task-form-snapshot">
    <div className="user-task-form-snapshot__title"><h3>Published version {form.version}</h3>{isLatest ? <StatusChip tone="success">Latest</StatusChip> : null}</div>
    {form.description ? <p>{form.description}</p> : null}
    <p>{isLatest ? "To change the form, publish a new version." : `Version ${latestVersion} is live.`} Open tasks keep the version they started with.</p>
    {form.fields.length ? <dl className="user-task-form-fields">{form.fields.map(field => <div key={field.key}>
      <dt>{field.label}</dt>
      <dd>{field.kind}{field.required ? " · Required" : ""}{field.readOnly ? " · Read only" : ""}</dd>
      <dd><code>{field.key}</code>{field.help ? <p>{field.help}</p> : null}{field.choices ? <p>Choices: {field.choices.join(", ")}</p> : null}
        {field.minimum != null ? <p>Minimum: {field.minimum}</p> : null}{field.maximum != null ? <p>Maximum: {field.maximum}</p> : null}
        {field.maxLength != null ? <p>Maximum characters: {field.maxLength}</p> : null}
      </dd>
    </div>)}</dl> : <p>This form version has no fields.</p>}
  </div>;
}
