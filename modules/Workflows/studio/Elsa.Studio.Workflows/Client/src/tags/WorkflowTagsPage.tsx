import { Tags } from "lucide-react";
import { StatusChip, StudioCollectionPage, StudioShellBreadcrumbs, useStudioListSearch } from "@elsa-workflows/studio-ui";
import { useStudioPagedCollection, useStudioRouteLocation, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { listWorkflowTags } from "../definitions/workflowOrganizationApi";
import { StudioLink } from "../shared/StudioLink";
import { WorkflowTagPage } from "./WorkflowTagPage";
import { workflowTagPath, workflowTagsPath } from "./workflowTagPaths";

type Props = { context: StudioEndpointContext; navigate(path: string): void };

export function WorkflowTagsRoute({ view, ...props }: Props & { view: "list" | "create" | "edit" }) {
  const { pathname } = useStudioRouteLocation();
  if (view === "list") return <WorkflowTagsPage {...props} />;
  const tagId = view === "edit" ? decodeURIComponent(pathname.split("/").pop()!) : undefined;
  return <WorkflowTagPage key={tagId} tagId={tagId} {...props} />;
}

function WorkflowTagsPage({ context, navigate }: Props) {
  const [search, setSearch] = useStudioListSearch();
  const term = search.trim();
  const { pages, ...tags } = useStudioPagedCollection(["workflow-tags", context.baseUrl, term], async (cursor, signal) => {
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
      create={canManage ? { onCreate: () => navigate(`${workflowTagsPath}/new`) } : undefined}
      onOpen={canManage ? tag => navigate(workflowTagPath(tag.id)) : undefined}
      empty={{ icon: <Tags size={20} />, description: canManage ? "Create a tag to group workflows." : "Creating a tag requires permission to manage tags." }}
      columns={[
        { id: "name", header: "Name", render: tag => canManage
          ? <StudioLink className="studio-row-link" href={workflowTagPath(tag.id)} navigateToStudioPath={navigate}>{tag.name}</StudioLink> : tag.name },
        { id: "kind", header: "Kind", render: tag => tag.mode === "marker" ? "Simple label" : tag.cardinality === "single" ? "One value per workflow" : "Several values per workflow" },
        { id: "description", header: "Description", priority: "low", render: tag => tag.description },
        { id: "status", header: "Status", kind: "status", render: tag => <StatusChip tone={tag.deprecated ? "neutral" : "success"}>{tag.deprecated ? "Retired" : "Active"}</StatusChip> }
      ]} />
  </>;
}
