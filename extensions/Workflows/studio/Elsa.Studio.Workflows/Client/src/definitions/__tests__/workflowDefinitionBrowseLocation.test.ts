import { describe, expect, it } from "vitest";
import {
  parseWorkflowDefinitionBrowseLocation,
  updateWorkflowDefinitionBrowseUrl,
  workflowBrowseKey,
  workflowBrowseLocationFromQuery,
  workflowBrowseQuery,
  type WorkflowDefinitionBrowseLocation
} from "../workflowDefinitionBrowseLocation";
import { updateWorkflowDefinitionIdInUrl } from "../workflowDefinitionUrl";

describe("workflow definition browse location", () => {
  it("comes back from the address with everything that selects workflows", () => {
    const location: WorkflowDefinitionBrowseLocation = {
      folderSelection: { id: " folder/with ?# and ünicode " }, listState: "deleted", search: "invoice approvals", tagFilters: [{ tagId: "team/ü", operator: "any", valueIds: ["finance#1"] }],
      includeDescendants: true, favoritesOnly: true, sort: "modified", publicationState: "published", viewId: "view/shared", columns: ["tags", "location"]
    };
    const url = updateWorkflowDefinitionBrowseUrl(new URL("https://studio.example/workflows/definitions?backend=authoring#details"), location);
    expect(parseWorkflowDefinitionBrowseLocation(url.search)).toEqual(location);
    expect(url.searchParams.get("backend")).toBe("authoring");
    expect(url.hash).toBe("#details");
  });

  it("leaves the usual list out of the address", () => {
    const source = new URL("https://studio.example/workflows/definitions?folderId=old&state=deleted&search=old&tagFilters=%5B%5D&view=mine");
    expect(updateWorkflowDefinitionBrowseUrl(source, parseWorkflowDefinitionBrowseLocation("")).search).toBe("");
  });

  it.each(["not-json", '[{"tagId":"team","operator":"unknown"}]', '[{"tagId":"team","operator":"any","valueIds":null}]'])("ignores tag conditions that it can't read: %s", raw => {
    expect(parseWorkflowDefinitionBrowseLocation(`?tagFilters=${encodeURIComponent(raw)}`).tagFilters).toEqual([]);
  });

  it("asks the server only for tag conditions that it accepts, and keeps the others in the address", () => {
    const location = { ...parseWorkflowDefinitionBrowseLocation(""), tagFilters: [{ tagId: "team", operator: "any" as const }, { tagId: "urgent", operator: "exists" as const }] };
    expect(workflowBrowseQuery(location).tagFilters).toEqual([{ tagId: "urgent", operator: "exists", valueIds: [] }]);
    const url = updateWorkflowDefinitionBrowseUrl(new URL("https://studio.example/workflows/definitions"), location);
    expect(parseWorkflowDefinitionBrowseLocation(url.search).tagFilters).toEqual(location.tagFilters);
  });

  it("recognizes a saved view in the form that the server returns", () => {
    const location = parseWorkflowDefinitionBrowseLocation(`?view=mine&columns=tags&tagFilters=${encodeURIComponent(JSON.stringify([
      { tagId: "urgent", operator: "exists" }, { tagId: "team", operator: "any", valueIds: ["support", "sales"] }
    ]))}`);
    const saved = workflowBrowseLocationFromQuery({
      searchTerm: null, state: "active", folderId: null, unfiled: false, includeDescendants: false, favoritesOnly: false, sort: "name", publicationState: null,
      tagFilters: [{ tagId: "team", operator: "any", valueIds: ["sales", "support"] }, { tagId: "urgent", operator: "exists", valueIds: [] }]
    }, "mine", ["name", "tags"]);
    expect(workflowBrowseKey(saved)).toBe(workflowBrowseKey(location));
    expect(workflowBrowseKey({ ...saved, tagFilters: [] })).not.toBe(workflowBrowseKey(location));
  });

  it("adds and removes only the definition selector when entering and leaving the designer", () => {
    const source = new URL(
      "https://studio.example/workflows/definitions?folderId=folder%2Fopaque&state=all&search=hello#result"
    );

    const opened = updateWorkflowDefinitionIdInUrl(source, "definition/opaque");
    expect(`${opened.pathname}${opened.search}${opened.hash}`).toBe(
      "/workflows/definitions?folderId=folder%2Fopaque&state=all&search=hello&definition=definition%2Fopaque#result"
    );

    const closed = updateWorkflowDefinitionIdInUrl(opened, null);
    expect(`${closed.pathname}${closed.search}${closed.hash}`).toBe(
      "/workflows/definitions?folderId=folder%2Fopaque&state=all&search=hello#result"
    );
  });
});
