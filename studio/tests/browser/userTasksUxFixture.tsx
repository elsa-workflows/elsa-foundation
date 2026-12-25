import { useState } from "react";
import { createRoot } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { reviewStudioNavigation, StudioHttpError, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { TasksPage } from "../../../extensions/UserTasks/studio/Elsa.Studio.UserTasks/Client/src/TasksPage";
import { TaskDetailPage } from "../../../extensions/UserTasks/studio/Elsa.Studio.UserTasks/Client/src/TaskDetailPage";
import { BasicTaskForm } from "../../../extensions/UserTasks/studio/Elsa.Studio.UserTasks/Client/src/TaskForm";
import { basicProvider } from "../../../extensions/UserTasks/studio/Elsa.Studio.UserTasks/Client/src/taskApi";
import "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/styles.css";
import "../../../extensions/UserTasks/studio/Elsa.Studio.UserTasks/Client/src/styles.css";
import { setAppearanceMode } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/appearance";

const params = new URLSearchParams(location.search);
const requests: unknown[] = [];
Object.assign(window, { taskRequests: requests });
setAppearanceMode(params.get("theme") === "dark" ? "dark" : "light");
const task = { id: "purchase", title: "Review purchase request with a long descriptive title", description: "Review the request and record your decision.", assigneeId: "alice", status: "Open", revision: 1,
  actions: ["Approve", "Reject"], optionalFormActions: [], prefill: {}, history: [{ operation: "created", actorId: "workflow", at: "2026-11-04T12:00:00Z" }],
  form: { id: "purchase", version: "1", name: "Purchase response", provider: "elsa.basic-forms/1", fields: [{ key: "Note", label: "Note", kind: "multiline", required: true, readOnly: false }] } };
const completedTask = { ...task, status: "Completed", decision: { response: { action: "Approve", data: { Note: "Saved response" } }, actorId: "alice" } };
const api = {
  dialogs: { confirm: async ({ message }: { message: string }) => window.confirm(message) },
  backendSession: { capabilities: { capabilities: [{ id: "elsa.api.user-tasks", contractVersion: "1", links: [
    { rel: "identity", href: "runtime/user-task-identity" }, { rel: "tasks", href: "runtime/user-tasks" }, { rel: "task", href: "runtime/user-tasks/{id}" },
    { rel: "complete", href: "runtime/user-tasks/{id}/complete" }, { rel: "reassign", href: "runtime/user-tasks/{id}/reassign" },
    { rel: "targets", href: "runtime/user-task-targets" }
  ] }] } },
  backend: { http: {
    getJson: async (path: string) => {
      if (path.includes("identity")) return { userId: "alice", canRead: !params.has("denied"), canAct: true, canManage: params.has("manage"), canReadForms: false, canManageForms: false };
      if (params.has("error")) throw new Error("The server is unavailable. Please try again.");
      if (path.includes("/runtime/user-task-targets")) return { users: [{ id: "bob", name: "Bob Builder" }], groups: [{ id: "finance", name: "Finance" }], moreUsers: false, moreGroups: false };
      const url = new URL(path, location.origin);
      if (path.includes("?")) {
        const search = url.searchParams.get("search")?.toLowerCase() ?? "";
        const items = params.has("empty") ? [] : params.has("two") ? [task, { ...task, id: "travel", title: "Approve travel request" }] : [task];
        return { items: items.filter(item => item.title.toLowerCase().includes(search)) };
      }
      return path.endsWith("/travel") ? { ...task, id: "travel", title: "Approve travel request" } : params.has("completed") ? completedTask : task;
    }, postJson: async (path: string, data: unknown) => {
      if (path.includes("/runtime/user-tasks/")) requests.push(data);
      if (path.includes("/runtime/user-tasks/") && params.has("ambiguous")) throw new StudioHttpError(0, "Connection lost");
      if (path.endsWith("/reassign")) {
        if (params.has("reassign-error")) throw new StudioHttpError(503, "Reassignment failed");
        const input = data as { revision: number; assigneeId: string | null; groupId: string | null };
        return { ...task, revision: input.revision + 1, assigneeId: input.assigneeId ?? undefined, groupId: input.groupId ?? undefined,
          history: [...task.history, { operation: "reassigned", actorId: "alice", at: "2026-11-21T01:00:00Z" }] };
      }
      return {};
    }
  } }, userTaskForms: { list: () => [{ id: "basic", provider: basicProvider, component: BasicTaskForm }] }
} as unknown as ElsaStudioModuleApi;
// This is isolated UI evidence. The fixture adapter supplies routing; the composed suite tests the real Studio router.
const fixturePath = location.pathname;
function Fixture() {
  const [taskId, setTaskId] = useState(params.get("task"));
  const navigate = async (path: string) => {
    if (!await reviewStudioNavigation(location.pathname, path)) return;
    const destination = new URL(path, location.origin);
    const matched = destination.pathname.match(/\/user-tasks\/([^/]+)$/);
    const id = matched ? decodeURIComponent(matched[1]) : null;
    const query = new URLSearchParams(params);
    if (id) query.set("task", id); else query.delete("task");
    for (const key of ["view", "search", "focusTask", "backend"]) {
      if (destination.searchParams.has(key)) query.set(key, destination.searchParams.get(key)!); else query.delete(key);
    }
    window.history.replaceState(window.history.state, "", `${fixturePath}?${query}`);
    setTaskId(id);
  };
  return taskId ? <TaskDetailPage api={api} id={taskId} navigate={navigate} /> : <TasksPage api={api} navigate={navigate} />;
}
createRoot(document.getElementById("root")!).render(<QueryClientProvider client={new QueryClient()}><main style={{ padding: 24, minWidth: 0 }}><Fixture /></main></QueryClientProvider>);
