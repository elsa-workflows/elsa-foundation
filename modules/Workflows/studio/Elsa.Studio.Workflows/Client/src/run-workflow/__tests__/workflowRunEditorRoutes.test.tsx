import React from "react";
import { describe, expect, it, vi } from "vitest";
import { register } from "../../module";
import { createEnumWorkflowRunInputEditorContribution } from "../workflowRunInputEditorContributions";
import { testApi } from "../../__tests__/routeRenderingHelpers";

describe("workflows module", () => {
  it("passes late module run-input contributions through every routed run surface", () => {
    const api = testApi();
    register(api);
    const editor = createEnumWorkflowRunInputEditorContribution({
      id: "contoso.order-status",
      supports: input => input.type.alias === "Contoso.OrderStatus",
      options: [{ value: "pending", label: "Pending" }]
    });
    api.workflowRunInputEditors!.add(editor);

    for (const routeId of ["workflows-definitions", "workflows-executables", "workflows-executable-inspector"]) {
      const route = api.routes.list().find(candidate => candidate.id === routeId);
      const renderRoute = route?.component as (props: { navigate(path: string): void }) => React.ReactElement<{ children: React.ReactNode }>;
      const boundary = renderRoute({ navigate: vi.fn() });
      const surface = React.Children.only(boundary.props.children) as React.ReactElement<{ runInputEditors: unknown[] }>;
      expect(surface.props.runInputEditors).toEqual([editor]);
    }
  });

  it("passes built-in and host-registered Test Run stimulus editors into the designer route", () => {
    const api = testApi();
    register(api);
    const customEditor = {
      id: "contoso.test-drive.custom-start",
      supports: ({ option }: { option: { driverId?: string | null } }) => option.driverId === "Contoso.CustomStart",
      component: () => null,
      validate: () => undefined,
      serialize: ({ draft }: { draft: string }) => JSON.parse(draft)
    };
    api.workflowTestStimulusEditors?.add(customEditor);

    const route = api.routes.list().find(candidate => candidate.id === "workflows-definitions")!;
    const renderRoute = route.component as (props: { navigate(path: string): void }) => React.ReactElement<{ children: React.ReactNode }>;
    const boundary = renderRoute({ navigate: vi.fn() });
    const surface = React.Children.only(boundary.props.children) as React.ReactElement<{ testStimulusEditors: unknown[] }>;

    expect(surface.props.testStimulusEditors).toContain(customEditor);
    const editorIds = (surface.props.testStimulusEditors as { id: string }[]).map(editor => editor.id);
    expect(editorIds).toHaveLength(4);
    expect(editorIds).toEqual(expect.arrayContaining([
      "elsa.workflows.test-stimulus.http-request",
      "elsa.workflows.test-stimulus.event",
      "elsa.workflows.test-stimulus.schedule-fire-now",
      customEditor.id
    ]));
  });

  it("keeps the JSON fallback when hosted by a pre-slot SDK registry", () => {
    const { workflowRunInputEditors: _unsupportedSlot, ...api } = testApi();

    expect(() => register(api)).not.toThrow();
    const route = api.routes.list().find(candidate => candidate.id === "workflows-definitions")!;
    const renderRoute = route.component as (props: { navigate(path: string): void }) => React.ReactElement<{ children: React.ReactNode }>;
    const boundary = renderRoute({ navigate: vi.fn() });
    const surface = React.Children.only(boundary.props.children) as React.ReactElement<{ runInputEditors: unknown[] }>;

    expect(surface.props.runInputEditors).toEqual([]);
  });
});
