export const workflowTagsPath = "/workflows/tags";
export const workflowTagPath = (id: string) => `${workflowTagsPath}/${encodeURIComponent(id)}`;
