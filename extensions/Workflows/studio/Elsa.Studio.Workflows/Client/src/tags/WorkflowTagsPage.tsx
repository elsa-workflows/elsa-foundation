import { useEffect, useRef, useState } from "react";
import { Tags } from "lucide-react";
import { SkeletonRows, StatusChip, StudioButton, StudioCollectionPage, StudioPage, StudioPageHeader, StudioResultState, StudioShellBreadcrumbs } from "@elsa-workflows/studio-ui";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { getWorkflowTag, listWorkflowTags, type WorkflowTag } from "../definitions/workflowOrganizationApi";
import { StudioLink } from "../shared/StudioLink";
import { usePagedCollection } from "../shared/usePagedCollection";
import { WorkflowTagEditor } from "./WorkflowTagEditor";

const tagsPath = "/workflows/tags";
const tagPath = (id: string) => `${tagsPath}/${encodeURIComponent(id)}`;
type EditorView = "create" | "edit";
type Props = { context: StudioEndpointContext; navigate(path: string): void };
type Loaded = { identity: string; context: StudioEndpointContext; canManage?: boolean; tag?: WorkflowTag; error?: string };

export function WorkflowTagsRoute({ view, ...props }: Props & { view: "list" | EditorView }) {
  return view === "list" ? <WorkflowTagsPage {...props} /> : <WorkflowTagEditorRoute view={view} {...props} />;
}

function WorkflowTagsPage({ context, navigate }: Props) {
  const [search, setSearch] = useState("");
  const term = search.trim();
  const { pages, ...tags } = usePagedCollection(["workflow-tags", context.baseUrl, term], async (cursor, signal) => {
    const page = await listWorkflowTags(context, term, cursor, signal);
    return { ...page, next: page.nextContinuationToken };
  });
  const canManage = pages[0]?.permissions?.canManageTags === true;
  return <>
    <StudioShellBreadcrumbs items={[{ href: "/workflows/definitions", label: "Definitions" }]} current="Workflow tags"
      renderLink={item => <StudioLink href={item.href} navigateToStudioPath={navigate}>{item.label}</StudioLink>} />
    <StudioCollectionPage title="Workflow tags" description="Labels that group workflows and help you find them."
      resource={{ singular: "tag", plural: "tags" }} getKey={tag => tag.id} {...tags}
      search={{ value: search, onChange: setSearch }}
      create={canManage ? { onCreate: () => navigate(`${tagsPath}/new`) } : undefined}
      onOpen={canManage ? tag => navigate(tagPath(tag.id)) : undefined}
      empty={{ icon: <Tags size={20} />, description: "Create a tag to group workflows." }}
      columns={[
        { id: "name", header: "Name", render: tag => canManage
          ? <StudioLink className="studio-row-link" href={tagPath(tag.id)} navigateToStudioPath={navigate}>{tag.name}</StudioLink> : tag.name },
        { id: "kind", header: "Kind", render: tag => tag.mode === "marker" ? "Simple label" : tag.cardinality === "single" ? "One value per workflow" : "Several values per workflow" },
        { id: "description", header: "Description", priority: "low", render: tag => tag.description },
        { id: "status", header: "Status", kind: "status", render: tag => <StatusChip tone={tag.deprecated ? "neutral" : "success"}>{tag.deprecated ? "Retired" : "Active"}</StatusChip> }
      ]} />
  </>;
}

/** Loads what the editor needs: the permission to manage tags and, for an existing tag, its values. */
function WorkflowTagEditorRoute({ context, view, navigate }: Props & { view: EditorView }) {
  const [pathname, setPathname] = useState(() => window.location.pathname);
  const [loaded, setLoaded] = useState<Loaded>();
  const loadedRef = useRef(loaded);
  loadedRef.current = loaded;
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    const sync = () => setPathname(window.location.pathname);
    window.addEventListener("popstate", sync);
    return () => window.removeEventListener("popstate", sync);
  }, []);
  const tagId = view === "edit" ? pathname.split("/").pop() ?? "" : "";
  const identity = `${view}:${tagId}`;
  useEffect(() => {
    // Activity reconnects effects when a retained tab returns. Its current resource and draft
    // are already loaded; explicit refresh/reload remains with the owning list/editor.
    const current = loadedRef.current;
    if (current?.context === context && current.identity === identity && current.canManage !== undefined) return;
    let active = true;
    void (async () => {
      try {
        const canManage = (await listWorkflowTags(context)).permissions?.canManageTags === true;
        if (!active) return;
        // The catalog's server-issued permission also guards direct create/edit navigation.
        const tag = canManage && view === "edit"
          ? await getWorkflowTag(context, decodeURIComponent(tagId)) : undefined;
        if (active) setLoaded({ identity, context, canManage, tag });
      } catch (error) {
        if (active) setLoaded({ identity, context, error: error instanceof Error ? error.message : "Check your access and try again." });
      }
    })();
    return () => { active = false; };
  }, [attempt, context, identity, tagId, view]);

  if (!loaded || loaded.context !== context || loaded.identity !== identity) return <SkeletonRows label="Loading workflow tag" />;
  if (!loaded.canManage) return <StudioPage>
    <StudioShellBreadcrumbs items={[{ href: "/workflows/definitions", label: "Definitions" }, { href: tagsPath, label: "Workflow tags" }]} current={view === "create" ? "New tag" : "Edit tag"}
      renderLink={item => <StudioLink href={item.href} navigateToStudioPath={navigate}>{item.label}</StudioLink>} />
    <StudioPageHeader title="Workflow tags" />
    <StudioResultState tone={loaded.error ? "danger" : undefined}
      title={loaded.error ? "The tag could not be loaded" : "Tag management is not allowed"}
      description={loaded.error ?? "You do not have permission to manage workflow tags."}
      actions={loaded.error ? <StudioButton onClick={() => { setLoaded(undefined); setAttempt(value => value + 1); }}>Try again</StudioButton> : undefined} />
  </StudioPage>;
  return <WorkflowTagEditor key={identity} context={context} tag={loaded.tag} onBack={() => navigate(tagsPath)} navigate={navigate} onCreated={tag => navigate(tagPath(tag.id))} />;
}
