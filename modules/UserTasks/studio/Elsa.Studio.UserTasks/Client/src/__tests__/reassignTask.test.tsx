// @vitest-environment jsdom
import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import type { ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import type { TaskActor, TaskItem } from "../taskApi";
import { TaskDetail } from "../TaskDetailPage";

const manager: TaskActor = { userId: "manager", canRead: true, canAct: false, canManage: true, canManageForms: false, canReadForms: false };
const task: TaskItem = { id: "task", title: "Purchase", assigneeId: "alice", actions: ["Approve"], optionalFormActions: [], prefill: {}, status: "Open", revision: 4, history: [] };
const links = [
  { rel: "task", href: "runtime/user-tasks/{id}" }, { rel: "reassign", href: "runtime/user-tasks/{id}/reassign" }, { rel: "targets", href: "runtime/user-task-targets" }
];
const firstPage = { users: [{ id: "8d1f", name: "Bob Builder" }], groups: [{ id: "77aa", name: "Finance" }], moreUsers: true, moreGroups: false };
const secondPage = { users: [{ id: "9e2c", name: "Carol" }], groups: [], moreUsers: false, moreGroups: false };

let container: HTMLElement; let root: Root;
beforeEach(() => { container = document.createElement("div"); document.body.append(container); root = createRoot(container); });
afterEach(() => { flushSync(() => root.unmount()); container.remove(); });

async function openDialog(postJson: ReturnType<typeof vi.fn>, laterPage = async (_path: string) => secondPage) {
  const getJson = vi.fn(async (path: string) => !path.includes("user-task-targets") ? task : path.includes("skip=0") ? firstPage : laterPage(path));
  const api = { notifications: { notify: vi.fn() }, backend: { http: { getJson, postJson } },
    backendSession: { capabilities: { capabilities: [{ id: "elsa.api.user-tasks", contractVersion: "1", links }] } } } as unknown as ElsaStudioModuleApi;
  flushSync(() => root.render(<TaskDetail api={api} id="task" identity={manager} onBack={vi.fn()} />));
  press(await found<HTMLButtonElement>('button[aria-label="Task actions"]'));
  press(await found<HTMLElement>('[role="menuitem"]'));
  await vi.waitFor(() => expect(names()).toContain("Bob Builder"));
}
async function found<T extends HTMLElement>(selector: string) {
  return await vi.waitFor(() => { const element = document.querySelector<T>(selector); expect(element).toBeTruthy(); return element!; });
}
function press(element: HTMLElement) { flushSync(() => element.click()); }
const picker = () => document.querySelector<HTMLSelectElement>('[role="dialog"] select')!;
const names = () => [...picker()?.options ?? []].map(option => option.textContent);
const button = (text: string) => [...document.querySelectorAll<HTMLButtonElement>('[role="dialog"] button')].find(item => item.textContent === text)!;
function choose(name: string) {
  flushSync(() => { picker().value = [...picker().options].find(option => option.textContent === name)!.value; picker().dispatchEvent(new Event("change", { bubbles: true })); });
}

it.each([
  ["Bob Builder", { assigneeId: "8d1f", groupId: null }],
  ["Finance", { assigneeId: null, groupId: "77aa" }]
])("moves a task to %s, chosen by name", async (name, target) => {
  const post = vi.fn().mockResolvedValue({ ...task, ...target, revision: 5 });
  await openDialog(post);
  expect(button("Reassign").disabled).toBe(true);
  choose(name);
  press(button("Reassign"));
  await vi.waitFor(() => expect(post).toHaveBeenCalledWith("/runtime/user-tasks/task/reassign", { revision: 4, requestId: expect.any(String), ...target }));
  await vi.waitFor(() => expect(document.querySelector('[role="dialog"]')).toBeNull());
});

it("reads further people and groups on request", async () => {
  await openDialog(vi.fn());
  press(button("More choices"));
  await vi.waitFor(() => expect(names()).toEqual(["Select a person or group", "Bob Builder", "Carol", "Finance"]));
  expect(button("More choices")).toBeUndefined();
});

it("keeps the chosen person when a later page fails and is asked for again", async () => {
  const thirdPage = { users: [{ id: "a3f0", name: "Dave" }], groups: [], moreUsers: false, moreGroups: false };
  let failed = false;
  await openDialog(vi.fn(), async path => {
    if (path.includes("skip=100")) return { ...secondPage, moreUsers: true };
    if (failed) return thirdPage;
    failed = true;
    throw new Error("The directory is unavailable.");
  });
  press(button("More choices"));
  await vi.waitFor(() => expect(names()).toContain("Carol"));
  choose("Carol");
  press(button("More choices"));
  await vi.waitFor(() => expect(button("Retry loading people and groups")).toBeTruthy());
  press(button("Retry loading people and groups"));
  await vi.waitFor(() => expect(names()).toContain("Dave"));
  expect(picker().selectedOptions[0].textContent).toBe("Carol");
});
