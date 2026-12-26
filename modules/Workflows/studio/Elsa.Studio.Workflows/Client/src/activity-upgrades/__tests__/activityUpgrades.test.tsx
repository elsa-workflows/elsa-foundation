import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ActivityUpgradesPage } from "../ActivityUpgradesPage";
import type { ActivityUpgradeApplyResult, ActivityUpgradePlan } from "../activityUpgradeTypes";
import { clearApiCapabilityCache } from "../../shared/capabilities";

const auth = vi.hoisted(() => ({ permissions: undefined as string[] | undefined }));
vi.mock("@elsa-workflows/studio-sdk", async original => {
  const sdk = await original<typeof import("@elsa-workflows/studio-sdk")>();
  return { ...sdk, useMay: () => (permission: string) => sdk.sessionMay(auth.permissions && { ...sdk.anonymousAuthSession, status: "authenticated", permissions: auth.permissions }, permission) };
});

const upgrades = "/workflows/activity-definitions/upgrades";
let unmount: (() => void) | undefined;

afterEach(() => {
  unmount?.();
  auth.permissions = undefined;
  document.body.replaceChildren();
  window.history.replaceState({}, "", "/");
  window.sessionStorage.clear();
  vi.restoreAllMocks();
  clearApiCapabilityCache();
});

describe("New activity upgrade", () => {
  it("suggests the newest two versions, preselects drafts and plans the upgrade of what is selected", async () => {
    const { container, navigate, posts } = open(`${upgrades}?definition=dependency`, { "POST /upgrade-plans": () => planOne(false) });
    await waitForText(container, "Invoice approval");

    expect(select(container, "From version").value).toBe("dependency-v1");
    expect(select(container, "To version").value).toBe("dependency-v2");
    expect(checkbox(container, "Invoice approval").checked).toBe(true);
    expect(checkbox(container, "Send invoice").checked).toBe(false);
    expect(container.textContent).toContain("Workflow draft, through Send invoice");
    await waitFor(() => expect(checkbox(container, "Packaged activity").disabled).toBe(true));

    expect(container.textContent).toContain("Gets upgraded too, because something you chose uses it.");
    click(checkbox(container, "Send invoice"));
    expect(container.textContent).not.toContain("Gets upgraded too");
    click(button(container, "Review upgrade"));
    await waitFor(() => expect(navigate).toHaveBeenCalledWith(`${upgrades}?plan=plan-1`));
    expect(posts).toEqual([{ url: "/upgrade-plans", body: {
      replacements: [{ fromVersionId: "dependency-v1", toVersionId: "dependency-v2" }],
      roots: [{ kind: "ActivityVersion", id: "activity-child-v1" }, { kind: "WorkflowDraft", id: "workflow-draft" }],
      includeTransitiveDependents: true,
      createDraftsForPublishedDependents: true
    } }]);
  });

  it("says what gets upgraded too when a user also uses the activity directly", async () => {
    const draft = { kind: "WorkflowDraft", definitionId: "workflow", draftId: "workflow-draft" };
    const { container } = open(`${upgrades}?definition=dependency`, {
      "GET /versions/dependency-v1/dependencies": () => ({ nextCursor: null, items: [
        { owner: draft, path: [], isDirect: true }, { owner: child, path: [], isDirect: true }, { owner: draft, path: [child], isDirect: false }
      ] })
    });
    await waitForText(container, "Gets upgraded too, because something you chose uses it.");
    expect(container.textContent).not.toContain("through Send invoice");
  });

  it("leaves a published workflow to its draft, which a second draft would hide", async () => {
    const { container } = open(`${upgrades}?definition=dependency`, {
      "GET /versions/dependency-v1/dependencies": () => ({ nextCursor: null, items: [
        { owner: { kind: "WorkflowVersion", definitionId: "workflow", versionId: "workflow-v3", version: "3.0.0" }, path: [], isDirect: true }
      ] }),
      "GET /design/workflows/definitions/workflow": () => ({ definition: { id: "workflow", name: "Invoice approval" }, draft: { id: "upgraded-draft" }, versions: [] })
    });
    await waitForText(container, "It already has a draft. Upgrade and publish that instead.");
    expect(container.textContent).toContain("0 of 0 selected");
  });

  it("doesn't offer an older version of a workflow, even when the newest no longer uses the activity", async () => {
    const { container } = open(`${upgrades}?definition=dependency`, {
      "GET /versions/dependency-v1/dependencies": () => ({ nextCursor: null, items: [
        { owner: { kind: "WorkflowVersion", definitionId: "workflow", versionId: "workflow-v9", version: "9.0.0" }, path: [], isDirect: true }
      ] }),
      "GET /design/workflows/definitions/workflow": () => ({ definition: { id: "workflow", name: "Invoice approval" }, draft: null, versions: [
        { id: "workflow-v9", version: "9.0.0" }, { id: "workflow-v10", version: "10.0.0" }
      ] })
    });
    await waitForText(container, "Workflow version 9.0.0. The workflow has a newer version, which would be undone.");
    expect(container.textContent).toContain("0 of 0 selected");
  });

  it("notices on a refresh that a workflow lost its draft", async () => {
    let draft: { id: string } | null = { id: "draft" };
    const { container } = open(`${upgrades}?definition=dependency`, {
      "GET /versions/dependency-v1/dependencies": () => ({ nextCursor: null, items: [
        { owner: { kind: "WorkflowVersion", definitionId: "workflow", versionId: "workflow-v3", version: "3.0.0" }, path: [], isDirect: true }
      ] }),
      "GET /design/workflows/definitions/workflow": () => ({ definition: { id: "workflow", name: "Invoice approval" }, draft, versions: [] })
    });
    await waitForText(container, "It already has a draft.");
    draft = null;
    container.querySelector<HTMLButtonElement>("button[aria-label='Refresh activity upgrades']")!.click();
    await waitForText(container, "0 of 1 selected");
  });

  it("suggests the final release over its release candidate", async () => {
    const { container } = open(`${upgrades}?definition=dependency`, {
      "GET /definitions/dependency/versions": () => page([
        version("dependency", "final", "1.0.0", "2026-07-02T00:00:00Z"), version("dependency", "candidate", "1.0.0-rc.1", "2026-07-01T00:00:00Z")
      ]),
      "GET /versions/candidate/dependencies": () => ({ nextCursor: null, items: [] })
    });
    await waitForText(container, "Nothing uses this version.");
    expect(select(container, "To version").value).toBe("final");
  });

  it("keeps the chosen activity and versions in the address", async () => {
    const { container } = open(upgrades, {});
    await waitForText(container, "Choose an activity");
    choose(select(container, "Activity"), "dependency");
    await waitForText(container, "Invoice approval");
    choose(select(container, "From version"), "dependency-v2");

    expect(window.location.search).toContain("definition=dependency&fromVersion=dependency-v2");
  });

  it("keeps the selection when the plan can't be made, and says so without the server's own words", async () => {
    const { container } = open(`${upgrades}?definition=dependency`, {
      "POST /upgrade-plans": () => { throw new StudioHttpError(409, "hidden owner activity-secret"); }
    });
    await waitForText(container, "Invoice approval");
    click(button(container, "Review upgrade"));

    await waitForText(container, "The server could not prepare the upgrade.");
    expect(checkbox(container, "Invoice approval").checked).toBe(true);
    expect(container.textContent).not.toContain("activity-secret");
  });
});

describe("Activity upgrades for a user who may only read", () => {
  it("shows what uses a version without offering to upgrade it", async () => {
    auth.permissions = ["activities/design:read"];
    const { container } = open(`${upgrades}?definition=dependency`, {});
    await waitForText(container, "Invoice approval");
    expect(container.textContent).toContain("You don't have permission to upgrade them.");
    expect(container.querySelectorAll("input[type=checkbox]")).toHaveLength(0);
    expect(buttons(container, "Review upgrade")).toHaveLength(0);
  });

  it("shows a plan without offering to apply it", async () => {
    auth.permissions = ["activities/design:read"];
    const { container } = open(`${upgrades}?plan=plan-1`, { "GET /upgrade-plans/plan-1": () => planOne(false) });
    await waitForText(container, "To do");
    expect(buttons(container, "Apply")).toHaveLength(0);
  });

  it("offers the upgrade to a user with the permission to manage activities", async () => {
    auth.permissions = ["activities/*:manage"];
    const { container } = open(`${upgrades}?plan=plan-1`, { "GET /upgrade-plans/plan-1": () => planOne(false) });
    await waitForText(container, "Send invoice");
    expect(buttons(container, "Apply")).toHaveLength(1);
  });
});

describe("Activity upgrade plan", () => {
  it("applies the first step, waits for its draft to be published, and continues with the next plan", async () => {
    let applied = false;
    let published = false;
    const { container, navigate, posts } = open(`${upgrades}?plan=plan-1`, {
      "GET /upgrade-plans/plan-1": () => planOne(applied),
      "POST /upgrade-plans/plan-1/apply": () => { applied = true; return childApplyResult(); },
      "GET /upgrade-plans/plan-1/receipts/receipt-child": () => receipt(childApplyResult()),
      "GET /definitions/activity-child/versions": () => page([
        version("activity-child", "activity-child-v1", "1.0.0", "2026-07-01T00:00:00Z"),
        ...published ? [
          version("activity-child", "activity-child-v2", "2.0.0", "2026-07-19T04:15:00Z"), version("activity-child", "activity-child-v3", "3.0.0", "2026-07-19T04:20:00Z")
        ] : []
      ]),
      "GET /versions/activity-child-v2": () => ({ versionId: "activity-child-v2", version: "2.0.0", sourceDraftId: "activity-child-draft" }),
      "GET /versions/activity-child-v3": () => ({ versionId: "activity-child-v3", version: "3.0.0", sourceDraftId: "someone-elses-draft" }),
      "POST /upgrade-plans/plan-1/refresh": () => planTwo(false)
    });
    await waitForText(container, "Send invoice");
    expect(container.textContent).toContain("Breaking change");
    expect(buttons(container, "Apply")).toHaveLength(1);

    click(button(container, "Apply"));
    await waitForText(container, "Not published yet");
    const draftLinks = [...container.querySelectorAll("a")].filter(link => link.textContent === "Open the draft");
    expect(draftLinks[0].getAttribute("href")).toBe("/workflows/activity-definitions?definition=activity-child&draft=activity-child-draft&returnPlan=plan-1&section=editor");
    expect(button(container, "Continue").getAttribute("aria-disabled")).toBe("true");

    published = true;
    click(button(container, "Check again"));
    await waitForText(container, "Version 2.0.0 is published");
    click(button(container, "Continue"));
    await waitFor(() => expect(navigate).toHaveBeenCalledWith(`${upgrades}?plan=plan-2`));
    expect(posts.at(-1)!.body).toEqual({ publications: [{
      receiptId: "receipt-child", publishedDrafts: [{ draftId: "activity-child-draft", publishedVersionId: "activity-child-v2" }]
    }] });
  });

  it("goes on in a browser tab that did not apply the earlier step", async () => {
    const { container } = open(`${upgrades}?plan=plan-1`, {
      "GET /upgrade-plans/plan-1": () => planOne(true),
      "GET /upgrade-plans/plan-1/receipts/receipt-child": () => receipt(childApplyResult())
    });
    await waitForText(container, "Publish before you continue");
    expect(button(container, "Continue")).toBeTruthy();
  });

  it("says that the drafts of applied steps could not be loaded, and loads them on Try again", async () => {
    let available = false;
    const { container } = open(`${upgrades}?plan=plan-1`, {
      "GET /upgrade-plans/plan-1": () => planOne(true),
      "GET /upgrade-plans/plan-1/receipts/receipt-child": () => {
        if (!available) throw new StudioHttpError(500, "hidden cause");
        return receipt(childApplyResult());
      }
    });
    await waitForText(container, "The server could not load the drafts of the applied steps.");
    available = true;
    click(button(container, "Try again"));
    await waitForText(container, "Publish before you continue");
  });

  it("finds out what became of a step when the answer got lost, without sending it again", async () => {
    let applied = false;
    const { container, posts } = open(`${upgrades}?plan=plan-2`, {
      "GET /upgrade-plans/plan-2": () => planTwo(applied),
      "POST /upgrade-plans/plan-2/apply": () => { applied = true; throw new Error("connection ended after commit"); },
      "GET /upgrade-plans/plan-2/receipts/*": () => receipt(finalApplyResult())
    });
    await waitForText(container, "Invoice approval");
    click(button(container, "Apply"));

    await waitForText(container, "All steps are applied.");
    await waitForText(container, "Open the draft");
    expect(posts).toHaveLength(1);
  });

  it("offers only to check again while the server is still working on a step", async () => {
    const { container, posts } = open(`${upgrades}?plan=plan-2`, {
      "GET /upgrade-plans/plan-2": () => planTwo(false),
      "POST /upgrade-plans/plan-2/apply": () => { throw new Error("connection ended early"); },
      "GET /upgrade-plans/plan-2/receipts/*": () => ({ ...receipt(finalApplyResult()), status: "preparing", result: null })
    });
    await waitForText(container, "Invoice approval");
    click(button(container, "Apply"));

    await waitForText(container, "Studio could not find out whether the step was applied.");
    expect(buttons(container, "Try again")).toHaveLength(0);
    expect(buttons(container, "Check again")).toHaveLength(1);
    expect(posts).toHaveLength(1);
  });

  it("applies the next step once a refresh shows that the unknown one was applied", async () => {
    let applied = false;
    const { container, posts } = open(`${upgrades}?plan=plan-2`, {
      "GET /upgrade-plans/plan-2": () => {
        const plan = planTwo(applied);
        return { ...plan, stages: [...plan.stages, { ...planTwo(false).stages[0], stageId: "stage-next", order: 20 }] };
      },
      "POST /upgrade-plans/plan-2/apply": () => { throw new Error("connection ended early"); },
      "GET /upgrade-plans/plan-2/receipts/*": () => ({ ...receipt(finalApplyResult()), status: "preparing", result: null })
    });
    await waitForText(container, "Invoice approval");
    click(button(container, "Apply"));
    await waitForText(container, "Studio could not find out whether the step was applied.");
    applied = true;
    click(container.querySelector<HTMLButtonElement>("button[aria-label='Refresh upgrade plan']")!);
    await waitFor(() => expect(container.textContent).not.toContain("Studio could not find out"));
    click(button(container, "Apply"));

    await waitFor(() => expect(posts).toHaveLength(2));
    expect(posts[1].body).toMatchObject({ stageId: "stage-next" });
  });

  it.each(["keeps", "refuses"])("sends a step again with the same key once the server says that it never received it, when the browser %s storage", async storage => {
    if (storage === "refuses") vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => { throw new DOMException("denied", "SecurityError"); });
    let applied = false;
    const { container, posts } = open(`${upgrades}?plan=plan-2`, {
      "GET /upgrade-plans/plan-2": () => planTwo(applied),
      "POST /upgrade-plans/plan-2/apply": () => {
        if (posts.length === 1) throw new Error("connection ended before the server");
        applied = true;
        return finalApplyResult();
      },
      "GET /upgrade-plans/plan-2/receipts/receipt-final": () => receipt(finalApplyResult()),
      "GET /upgrade-plans/plan-2/receipts/*": () => { throw new StudioHttpError(404, "hidden receipt"); }
    });
    await waitForText(container, "Invoice approval");
    button(container, "Apply").focus();
    click(button(container, "Apply"));
    await waitForText(container, "The server never received this step.");
    expect(document.activeElement).toBe(button(container, "Try again"));
    click(button(container, "Try again"));

    await waitForText(container, "All steps are applied.");
    expect(document.activeElement?.tagName).toBe("LI");
    expect(posts).toHaveLength(2);
    expect(posts[1].body).toEqual(posts[0].body);
  });

  it("offers to prepare the same upgrade again when the plan is outdated", async () => {
    const { container, navigate } = open(`${upgrades}?plan=plan-1`, {
      "GET /upgrade-plans/plan-1": () => planOne(false),
      "POST /upgrade-plans/plan-1/apply": () => { throw new StudioHttpError(409, "hidden identity", null, { errorCode: "activity.upgrade.stale-plan" }); }
    });
    await waitForText(container, "Send invoice");
    click(button(container, "Apply"));

    await waitForText(container, "Something in this plan changed");
    expect(container.textContent).not.toContain("hidden identity");
    expect(buttons(container, "Apply")).toHaveLength(0);
    click(button(container, "Prepare again"));
    expect(navigate).toHaveBeenCalledWith(`${upgrades}?definition=dependency&fromVersion=dependency-v1&toVersion=dependency-v2`);
  });

  it("says in its own words why a plan can't be applied, and offers no step", async () => {
    const { container } = open(`${upgrades}?plan=plan-1`, {
      "GET /upgrade-plans/plan-1": () => ({ ...planOne(false), diagnostics: [
        { ...waitsForPublication, code: "activity.upgrade.root-not-affected", subject: { kind: "ActivityVersion", id: "gone" } }
      ] })
    });
    await waitForText(container, "Something you selected no longer uses the old version.");
    expect(container.textContent).toContain("Waits for an earlier step");
    expect(buttons(container, "Apply")).toHaveLength(0);
    expect(container.querySelectorAll(".studio-alert")).toHaveLength(1);
  });

  it("says that a plan can't be opened without naming what the server hides", async () => {
    const { container } = open(`${upgrades}?plan=hidden-plan`, {
      "GET /upgrade-plans/hidden-plan": () => { throw new StudioHttpError(403, "secret plan for hidden-definition"); }
    });
    await waitForText(container, "You don't have permission to load it.");
    expect(container.textContent).not.toMatch(/hidden-definition|secret plan|hidden-plan/);
  });
});

type Handlers = Record<string, () => unknown>;

/** Handlers are named by method and path below `design/activities`; a trailing `*` matches the rest. */
function open(path: string, handlers: Handlers) {
  window.history.replaceState({}, "", path);
  const posts: Array<{ url: string; body: unknown }> = [];
  const all: Handlers = { ...handlers, ...Object.fromEntries(Object.entries(library).filter(([key]) => !(key in handlers))) };
  const answer = (method: string, url: string) => {
    const request = `${method} ${url.replace(/^\/?design\/activities/, "").split("?")[0]}`;
    const key = request in all ? request : Object.keys(all).find(name => name.endsWith("*") && request.startsWith(name.slice(0, -1)));
    if (!key) throw new Error(`Unexpected ${request}`);
    return all[key]();
  };
  const context = {
    baseUrl: `test://activity-upgrades-${Math.random()}`,
    http: {
      getJson: vi.fn(async (url: string) => url === "/capabilities" ? capabilities : answer("GET", url)),
      postJson: vi.fn(async (url: string, body: unknown) => {
        posts.push({ url: url.replace(/^\/?design\/activities/, ""), body });
        return answer("POST", url);
      })
    }
  } as unknown as StudioEndpointContext;
  const navigate = vi.fn();
  const container = document.body.appendChild(document.createElement("div"));
  const root = createRoot(container);
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  flushSync(() => root.render(<QueryClientProvider client={client}><ActivityUpgradesPage context={context} navigate={navigate} /></QueryClientProvider>));
  unmount = () => flushSync(() => root.unmount());
  return { container, navigate, posts };
}

const capabilities = { capabilities: [{ id: "elsa.api.activity-design", contractVersion: "1", links: [
  { rel: "activity-definitions", href: "design/activities/definitions" },
  { rel: "activity-definition", href: "design/activities/definitions/{definitionId}", templated: true },
  { rel: "activity-definition-versions", href: "design/activities/definitions/{definitionId}/versions", templated: true },
  { rel: "activity-definition-version", href: "design/activities/versions/{versionId}", templated: true },
  { rel: "activity-upgrade-plans", href: "design/activities/upgrade-plans" },
  { rel: "activity-upgrade-plan", href: "design/activities/upgrade-plans/{planId}", templated: true },
  { rel: "activity-upgrade-plan-apply", href: "design/activities/upgrade-plans/{planId}/apply", templated: true },
  { rel: "activity-upgrade-apply-receipt", href: "design/activities/upgrade-plans/{planId}/receipts/{receiptId}", templated: true },
  { rel: "activity-upgrade-plan-refresh", href: "design/activities/upgrade-plans/{planId}/refresh", templated: true }
] }, { id: "elsa.api.workflow-design", contractVersion: "1", links: [{ rel: "workflow-definitions", href: "design/workflows/definitions" }] }] };

const page = (items: unknown[]) => ({ items, hasMore: false, continuation: null });
const activity = (definitionId: string, displayName: string, kind = "design") => ({
  definition: { definitionId, displayName, contentAuthority: { kind } }, lifecycle: { draftCount: 0, versionCount: 2 }, actions: []
});
const version = (definitionId: string, versionId: string, number: string, publishedAt: string) => ({
  version: { versionId, definitionId, version: number, lifecycle: "active", publishedAt }, actions: []
});
const child = { kind: "ActivityVersion", definitionId: "activity-child", versionId: "activity-child-v1", version: "1.0.0" };

/** An activity with two versions. An activity uses it, and a workflow uses that activity. */
const library: Handlers = {
  "GET /definitions": () => page([activity("dependency", "Create invoice")]),
  "GET /definitions/dependency": () => activity("dependency", "Create invoice"),
  "GET /definitions/activity-child": () => activity("activity-child", "Send invoice"),
  "GET /definitions/packaged": () => activity("packaged", "Packaged activity", "package"),
  "GET /design/workflows/definitions/workflow": () => ({ definition: { id: "workflow", name: "Invoice approval" }, draft: null, versions: [] }),
  "GET /definitions/dependency/versions": () => page([
    version("dependency", "dependency-v1", "1.0.0", "2026-07-01T00:00:00Z"), version("dependency", "dependency-v2", "2.0.0", "2026-07-02T00:00:00Z")
  ]),
  "GET /versions/dependency-v1/dependencies": () => ({ nextCursor: null, items: [
    { owner: child, path: [], isDirect: true },
    { owner: { kind: "WorkflowDraft", definitionId: "workflow", draftId: "workflow-draft" }, path: [child], isDirect: false },
    { owner: { kind: "ActivityVersion", definitionId: "packaged", versionId: "packaged-v1", version: "1.0.0" }, path: [], isDirect: true }
  ] })
};

const receipt = (result: ActivityUpgradeApplyResult) => ({
  receiptId: result.receiptId, planId: result.planId, stageId: result.stageId, status: "applied",
  createdAt: result.appliedAt, updatedAt: result.appliedAt, result, diagnostics: []
});

/** The server lists the diagnostics of a step in the plan too. */
const waitsForPublication = {
  code: "activity.upgrade.requires-published-version", severity: "error", message: "hidden server text", subject: { kind: "WorkflowDraft", id: "workflow-draft" }
};

function planOne(applied: boolean): ActivityUpgradePlan {
  return {
    planId: "plan-1",
    createdAt: "2026-07-19T04:00:00Z",
    expiresAt: "2026-07-19T05:00:00Z",
    status: applied ? "awaitingPublication" : "ready",
    replacements: [{
      from: { definitionId: "dependency", versionId: "dependency-v1", version: "1.0.0", templateHash: "hash-1" },
      to: { definitionId: "dependency", versionId: "dependency-v2", version: "2.0.0", templateHash: "hash-2" }
    }],
    expectedSnapshots: [
      { kind: "ActivityVersion", id: "activity-child-v1", definitionId: "activity-child", revision: null, headVersionId: "activity-child-v1" },
      { kind: "WorkflowDraft", id: "workflow-draft", definitionId: "workflow", revision: 7, headVersionId: "workflow-v3" }
    ],
    steps: [
      {
        stepId: "step-child",
        order: 10,
        target: { kind: "ActivityDraft", definitionId: "activity-child", sourceVersionId: "activity-child-v1" },
        action: "cloneActivityVersion",
        dependsOnStepIds: [],
        replacements: [{ occurrenceId: "child-node", fromVersionId: "dependency-v1", toVersionId: "dependency-v2" }],
        expectedRevision: null,
        expectedDefinitionHeadVersionId: "activity-child-v1",
        resultingDiff: {
          compatibility: "breaking",
          requiredBump: "major",
          behaviorChanged: true,
          summary: { breaking: 1, additive: 0, nonBehavioral: 0, warnings: 0 }
        },
        diagnostics: [],
        stageId: "stage-child"
      },
      {
        stepId: "step-parent",
        order: 20,
        target: { kind: "WorkflowDraft", definitionId: "workflow", draftId: "workflow-draft", revision: 7 },
        action: "updateDraft",
        dependsOnStepIds: ["step-child"],
        replacements: [{ occurrenceId: "parent-node", fromVersionId: "activity-child-v1", toVersionId: "activity-child-v2" }],
        expectedRevision: 7,
        expectedDefinitionHeadVersionId: "workflow-v3",
        resultingDiff: null,
        diagnostics: [waitsForPublication],
        stageId: "stage-parent"
      }
    ],
    stages: [
      { stageId: "stage-child", order: 10, status: applied ? "applied" : "ready", receiptId: applied ? "receipt-child" : null, stepIds: ["step-child"], dependsOnStageIds: [] },
      { stageId: "stage-parent", order: 20, status: "awaitingPublication", stepIds: ["step-parent"], dependsOnStageIds: ["stage-child"] }
    ],
    binding: {
      roots: [{ kind: "ActivityVersion", id: "activity-child-v1" }],
      includeTransitiveDependents: true,
      createDraftsForPublishedDependents: true,
      accessProfileFingerprint: "private-access-profile",
      selectedClosure: [
        { kind: "ActivityVersion", definitionId: "activity-child", versionId: "activity-child-v1", version: "1.0.0" },
        { kind: "WorkflowDraft", definitionId: "workflow", draftId: "workflow-draft", revision: 7 }
      ]
    },
    diagnostics: [waitsForPublication],
    predecessorPlanId: null,
    successorPlanId: applied ? "plan-2" : null
  };
}

function planTwo(applied: boolean): ActivityUpgradePlan {
  const parent = { ...planOne(true).steps[1], diagnostics: [] };
  return {
    ...planOne(true),
    diagnostics: [],
    planId: "plan-2",
    status: applied ? "applied" : "ready",
    replacements: [
      ...planOne(true).replacements,
      {
        from: { definitionId: "activity-child", versionId: "activity-child-v1", version: "1.0.0", templateHash: "hash-child-1" },
        to: { definitionId: "activity-child", versionId: "activity-child-v2", version: "2.0.0", templateHash: "hash-child-2" }
      }
    ],
    steps: [parent],
    stages: [{ stageId: "stage-parent", order: 10, status: applied ? "applied" : "ready", receiptId: applied ? "receipt-final" : null, stepIds: ["step-parent"], dependsOnStageIds: [] }],
    predecessorPlanId: "plan-1",
    successorPlanId: null
  };
}

function childApplyResult(): ActivityUpgradeApplyResult {
  return {
    planId: "plan-1",
    status: "awaitingPublication",
    appliedAt: "2026-07-19T04:10:00Z",
    drafts: [{ kind: "ActivityDraft", draftId: "activity-child-draft", definitionId: "activity-child", revision: 1, created: true, sourceVersionId: "activity-child-v1" }],
    diagnostics: [],
    receiptId: "receipt-child",
    stageId: "stage-child",
    awaitingPublications: [{
      draftKind: "ActivityDraft",
      draftId: "activity-child-draft",
      definitionId: "activity-child",
      revision: 1,
      sourceVersionId: "activity-child-v1",
      requiredByStageIds: ["stage-parent"]
    }]
  };
}

function finalApplyResult(): ActivityUpgradeApplyResult {
  return {
    planId: "plan-2",
    status: "applied",
    appliedAt: "2026-07-19T04:20:00Z",
    drafts: [{ kind: "WorkflowDraft", draftId: "workflow-draft", definitionId: "workflow", revision: 8, created: false }],
    diagnostics: [],
    receiptId: "receipt-final",
    stageId: "stage-parent",
    awaitingPublications: []
  };
}

const buttons = (container: HTMLElement, text: string) => [...container.querySelectorAll("button")].filter(candidate => candidate.textContent === text);

function button(container: HTMLElement, text: string) {
  const [found] = buttons(container, text);
  if (!found) throw new Error(`Button '${text}' not found.`);
  return found;
}

function control<T extends HTMLElement>(container: HTMLElement, tag: string, label: string) {
  const found = [...container.querySelectorAll("label")].find(candidate => candidate.textContent?.startsWith(label));
  const element = found && (found.querySelector<T>(tag) ?? (found.htmlFor ? document.getElementById(found.htmlFor) as T | null : null));
  if (!element) throw new Error(`Field '${label}' not found.`);
  return element;
}
const checkbox = (container: HTMLElement, label: string) => control<HTMLInputElement>(container, "input", label);
const select = (container: HTMLElement, label: string) => control<HTMLSelectElement>(container, "select", label);

function click(element: HTMLElement) {
  flushSync(() => element.click());
}

function choose(element: HTMLSelectElement, value: string) {
  element.value = value;
  flushSync(() => element.dispatchEvent(new Event("change", { bubbles: true })));
}

async function waitFor(assertion: () => void) {
  await vi.waitFor(assertion, { timeout: 3_000, interval: 10 });
}

async function waitForText(container: HTMLElement, text: string) {
  await waitFor(() => expect(container.textContent).toContain(text));
}
