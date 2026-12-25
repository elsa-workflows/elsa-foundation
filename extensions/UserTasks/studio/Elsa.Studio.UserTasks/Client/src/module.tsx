import { StudioPage, StudioResultState, StudioShellBreadcrumbs } from "@elsa-workflows/studio-ui";
import React, { useRef, useState } from "react";
import { ClipboardList, FileText } from "lucide-react";
import { useStudioRouteLocation } from "@elsa-workflows/studio-sdk";
import type { ElsaStudioModuleApi, StudioActivityPropertyEditorGroupProps } from "@elsa-workflows/studio-sdk";
import { TasksPage } from "./TasksPage";
import { TaskDetailPage } from "./TaskDetailPage";
import { FormsPage } from "./FormsPage";
import { ContributedTaskForm } from "./TaskForm";
import { builtInTaskFieldControls } from "./fieldControls";
import { formsPath } from "./taskNavigation";
import { ActionsEditor, AssignmentEditor, AssignmentGroupEditor, FormEditor } from "./PropertyEditors";
import { FormPicker } from "./FormPicker";
import { basicProvider, taskAuthoringCapability, taskCapability, taskFormsCapability, taskInboxCapability } from "./taskApi";
import "./styles.css";
function FormRoute({ api, navigate }: { api: ElsaStudioModuleApi; navigate(path: string): void }) {
  const encodedId = useStudioRouteLocation().pathname.match(/\/user-tasks\/forms\/([^/]+)$/)?.[1];
  let id: string | undefined;
  try { id = encodedId && decodeURIComponent(encodedId); }
  catch { return <StudioResultState tone="danger" title="Invalid form address" description="Open Task forms and select a form to continue." />; }
  return <AddressedFormsPage api={api} formId={id} navigate={navigate} />;
}
/** Mounts a new page for each address, except when the first save of a new form gives its open editor one. */
function AddressedFormsPage({ api, formId, navigate }: { api: ElsaStudioModuleApi; formId?: string; navigate(path: string): void }) {
  const createdId = useRef<string | undefined>(undefined);
  const [page, setPage] = useState({ formId, instance: 0 });
  if (page.formId !== formId) setPage({ formId, instance: formId && formId === createdId.current ? page.instance : page.instance + 1 });
  return <FormsPage key={page.instance} api={api} formId={formId} navigate={navigate}
    onCreated={id => { createdId.current = id; navigate(formsPath(id)); }} />;
}
function DetailRoute({ api, navigate }: { api: ElsaStudioModuleApi; navigate(path: string): void }) {
  const location = useStudioRouteLocation();
  let id: string;
  try { id = decodeURIComponent(location.pathname.split("/").at(-1) ?? ""); } catch {
    return <StudioPage><StudioShellBreadcrumbs items={[{ label: "User tasks", onClick: () => navigate("/user-tasks") }]} current="Invalid task address" />
      <StudioResultState tone="danger" title="Invalid task address" description="Open the collection and select a record to continue." /></StudioPage>;
  }
  return <TaskDetailPage key={id} api={api} id={id} navigate={navigate} />;
}
export function register(api: ElsaStudioModuleApi) {
  // Both form routes share one component, so that moving between them can keep the page mounted.
  const Forms = ({ navigate }: { navigate(path: string): void }) => <FormRoute api={api} navigate={navigate} />;
  for (const control of builtInTaskFieldControls) api.userTaskFieldControls?.add(control);
  api.userTaskForms?.add({ id: "user-tasks.basic", provider: basicProvider, component: props => <ContributedTaskForm {...props} controls={api.userTaskFieldControls} /> });
  api.featureAreas.add({ id: "user-tasks", title: "User tasks", navGroup: "Workspace", order: 30, description: "Assigned work, group queues and reusable forms.", ownedPaths: ["/user-tasks"], required: false, defaultEnabled: true,
    nav: { title: "User tasks", icon: ClipboardList, path: "/user-tasks", placement: "operate", order: 30, items: [
      { title: "Inbox", icon: ClipboardList, path: "/user-tasks", placement: "operate", order: 40, requiresBackend: taskInboxCapability, requiresPermission: ["user-tasks:read", "user-tasks:manage"] },
      { title: "Task forms", icon: FileText, path: "/user-tasks/forms", placement: "operate", order: 41, requiresBackend: taskFormsCapability, requiresPermission: ["user-task-forms:read", "user-task-forms:manage"] }
    ], requiresBackend: taskCapability, requiresPermission: ["user-tasks:read", "user-tasks:manage", "user-task-forms:read", "user-task-forms:manage"] },
    routes: [
      { id: "user-tasks.forms", path: "/user-tasks/forms", label: "Task forms", requiresBackend: taskFormsCapability, component: Forms },
      { id: "user-tasks.form", path: "/user-tasks/forms/:formId", label: "Task form", requiresBackend: taskFormsCapability, workspace: { resourceKey: location => location.pathname }, component: Forms },
      { id: "user-tasks.detail", path: "/user-tasks/:id", label: "Task", requiresBackend: taskInboxCapability, workspace: { resourceKey: location => { try { return `user-task:${decodeURIComponent(location.pathname.split("/").at(-1) ?? "")}`; } catch { return null; } } }, component: ({ navigate }) => <DetailRoute api={api} navigate={navigate} /> },
      { id: "user-tasks", path: "/user-tasks", label: "User tasks", requiresBackend: taskInboxCapability, component: ({ navigate }) => <TasksPage api={api} navigate={navigate} /> }
    ] });
  api.propertyEditors.add({ id: "user-tasks.actions", requiresBackend: taskAuthoringCapability, order: 50, supportsValidationReporting: true, supports: (descriptor, context) => descriptor.uiHint === "user-task-actions" && context.scope === "collection", component: ActionsEditor });
  const assignmentPropertyGroup = {
    id: "assignment",
    label: "Assignment",
    description: "Assign this task to one person or one group. Choose an assignee or a group—not both.",
    inputKeys: ["AssigneeId", "GroupId"],
    component: (props: StudioActivityPropertyEditorGroupProps) => <AssignmentGroupEditor {...props} api={api} />
  };
  for (const group of [false, true]) api.propertyEditors.add({ id: `user-tasks.${group ? "group" : "user"}`, requiresBackend: taskAuthoringCapability, presentsField: true, propertyGroup: assignmentPropertyGroup, order: 50, supportsValidationReporting: true, readsActivityContext: true,
    supports: descriptor => descriptor.uiHint === (group ? "user-task-group" : "user-task-user"), component: props => <AssignmentEditor {...props} api={api} group={group} /> });
  const taskFormPropertyGroup = {
    id: "task-form",
    label: "Task form",
    inputKeys: ["FormId", "FormVersion"],
    preserveSiblingOnExpression: true,
    component: (props: StudioActivityPropertyEditorGroupProps) => <FormPicker {...props} api={api} />
  };
  api.propertyEditors.add({ id: "user-tasks.form", requiresBackend: taskFormsCapability, presentsField: true, propertyGroup: taskFormPropertyGroup, order: 50, supportsValidationReporting: true, readsActivityContext: true, supports: (descriptor, context) => ["user-task-form", "user-task-form-version"].includes(descriptor.uiHint ?? "") || (descriptor.name === "FormVersion" && Object.hasOwn(context.inputValues ?? {}, "OptionalFormActions") && Object.hasOwn(context.inputValues ?? {}, "FormId")), component: props => <FormEditor {...props} api={api} /> });
}
