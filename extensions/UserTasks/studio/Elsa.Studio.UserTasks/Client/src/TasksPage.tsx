import { useEffect, useRef, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { Inbox } from "lucide-react";
import { isStudioWorkspaceTabClick, openStudioWorkspaceTab, useStudioListError, useStudioPagedCollection, useStudioRouteLocation, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { StudioCollectionPage, type StudioCollectionPageColumn } from "@elsa-workflows/studio-ui";
import { FormsPage } from "./FormsPage";
import { actor, hasTaskOperation, list, type TaskActor, type TaskItem } from "./taskApi";
import { TaskStatus } from "./TaskStatus";
import { taskAssignment } from "./taskPeople";
import { readTaskBrowseLocation, replaceTaskBrowseLocation, taskDetailPath } from "./taskNavigation";

type Props = { api: ElsaStudioModuleApi; navigate(path: string): void };

const inbox = {
  title: "User tasks", resource: { singular: "task", plural: "tasks" }, getKey: (task: TaskItem) => task.id,
  empty: { icon: <Inbox size={20} />, description: "Tasks that a workflow assigns to you appear here." }
};
const columns = (identity?: TaskActor, renderTitle = (task: TaskItem): React.ReactNode => task.title): StudioCollectionPageColumn<TaskItem>[] => [
  { id: "title", header: "Task", render: renderTitle },
  { id: "assignment", header: "Assignment", render: task => taskAssignment(identity, task) || "Unassigned" },
  { id: "status", header: "Status", kind: "status", render: task => <TaskStatus status={task.status} /> }
];

/** Shows the inbox. A user who may only work with forms gets those instead. */
export function TasksPage({ api, navigate }: Props) {
  const queryKey = ["user-task-identity", api.backend.baseUrl];
  const identity = useQuery({ queryKey, queryFn: () => actor(api), staleTime: 0, retry: false });
  const { message } = useStudioListError(queryKey, identity.error);
  const refreshIdentity = async () => { await identity.refetch(); };
  const user = identity.data;
  if (user?.canRead || user?.canManage) return <TaskInbox api={api} navigate={navigate} identity={user} refreshIdentity={refreshIdentity} />;
  if (user?.canReadForms || user?.canManageForms) return <FormsPage api={api} navigate={navigate} />;
  return <StudioCollectionPage {...inbox} columns={columns()} items={[]} loading={identity.isFetching}
    error={user ? "You don't have permission to view tasks." : message} onRefresh={refreshIdentity} />;
}

function TaskInbox({ api, navigate, identity, refreshIdentity }: Props & { identity: TaskActor; refreshIdentity(): Promise<void> }) {
  const location = useStudioRouteLocation();
  const [browse, setBrowse] = useState(() => readTaskBrowseLocation(location.search));
  useEffect(() => {
    const update = () => setBrowse(readTaskBrowseLocation(window.location.search));
    window.addEventListener("popstate", update);
    return () => window.removeEventListener("popstate", update);
  }, []);
  const { view, search, focusTask } = browse;
  const changeBrowse = (change: { view?: string; search?: string }) => {
    const next = { view, search, ...change };
    setBrowse(next);
    replaceTaskBrowseLocation(next);
  };
  const term = search.trim();
  const tasks = useStudioPagedCollection(["user-tasks", api.backend.baseUrl, view, term], cursor => list(api, view, cursor, term));

  // Coming back from a task, continue at that task.
  const searchInput = useRef<HTMLInputElement>(null);
  const returnLink = useRef<HTMLAnchorElement>(null);
  useEffect(() => {
    const target = returnLink.current ?? searchInput.current;
    // The page has the focus since it opened, unless the user already moved on.
    if (focusTask && !tasks.loading && target && document.activeElement?.contains(target)) target.focus();
  }, [focusTask, tasks.loading]);

  const readOnly = !["claim", "release", "reassign", "complete"].some(operation => hasTaskOperation(api, operation));
  const open = (task: TaskItem) => { replaceTaskBrowseLocation(browse, task.id); navigate(taskDetailPath(task.id, browse)); };
  return <StudioCollectionPage {...inbox} {...tasks} onOpen={open}
    onRefresh={async () => { await Promise.all([refreshIdentity(), tasks.onRefresh()]); }}
    description={readOnly ? "Work for you and your groups. This backend shows tasks, but takes no responses." : "Work for you and your groups."}
    views={{ value: view, onChange: id => changeBrowse({ view: id }), options: [
      { id: "mine", label: "My tasks" }, { id: "queue", label: "Group queue" }, { id: "history", label: "History" },
      ...(identity.canManage ? [{ id: "all", label: "All tasks" }] : [])
    ] }}
    search={{ value: search, onChange: value => changeBrowse({ search: value }), inputRef: searchInput }}
    columns={columns(identity, task => <a ref={task.id === focusTask ? returnLink : undefined} className="studio-row-link" href={taskDetailPath(task.id, browse)} onClick={event => {
      if (isStudioWorkspaceTabClick(event) && openStudioWorkspaceTab(taskDetailPath(task.id, browse))) { event.preventDefault(); return; }
      if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
      event.preventDefault();
      open(task);
    }}>{task.title}</a>)} />;
}
