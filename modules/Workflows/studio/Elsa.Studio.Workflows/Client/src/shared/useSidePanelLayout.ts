import React from "react";
import { resolveStudioAdaptiveSidePanelLayout, useStudioSidePanelLayout, type StudioAdaptiveSidePanelLayout, type StudioSidePanelLayoutStorageKeys } from "@elsa-workflows/studio-ui";
import {
  workflowInspectorCollapsedStorageKey,
  workflowInspectorWidthStorageKey,
  workflowPaletteCollapsedStorageKey,
  workflowPaletteWidthStorageKey,
  workflowSidePanelMaximizedStorageKey
} from "../editor/constants";
import type { WorkflowSidePanel } from "../editor/editorTypes";

const workflowPanelSelectors = { palette: ".wf-palette", inspector: ".wf-inspector" };

export type SidePanelLayoutStorageKeys = StudioSidePanelLayoutStorageKeys;

export interface SidePanelLayoutOptions {
  palettePresent?: boolean;
}

export type AdaptiveSidePanelLayout = StudioAdaptiveSidePanelLayout;

export type SidePanelEditorBodyStyle = React.CSSProperties & {
  "--wf-palette-width": string;
  "--wf-inspector-width": string;
};

/**
 * Resolves rendered panel sizes from the available workbench width without changing the saved
 * user preferences. On a compact workbench (900px or less) only one side panel is open at a time:
 * while the inspector is wanted (open, or saved open while a phone waits for it to be asked for) the
 * activity palette is a rail until it is asked for, and asking for it is session-only. At phone width
 * (768px or less) the inspector is a rail until it is explicitly opened, so with the default
 * preferences both start as rails; without a wanted inspector the palette is a rail only where it would
 * leave the canvas below its minimum. Hosts without a palette allocate that width and its resize
 * handle directly to the canvas and inspector.
 */
export function resolveAdaptiveSidePanelLayout(input: {
  containerWidth: number;
  preferredPaletteWidth: number;
  preferredInspectorWidth: number;
  paletteCollapsed: boolean;
  inspectorCollapsed: boolean;
  maximizedSidePanel: WorkflowSidePanel | null;
  responsiveExpandedSide: WorkflowSidePanel | null;
  inspectorRequested?: boolean;
  paletteRequested?: boolean;
  resizePriority?: WorkflowSidePanel | null;
  palettePresent?: boolean;
}): AdaptiveSidePanelLayout {
  return resolveStudioAdaptiveSidePanelLayout(input);
}

const workflowSidePanelStorageKeys: SidePanelLayoutStorageKeys = {
  paletteWidth: workflowPaletteWidthStorageKey,
  inspectorWidth: workflowInspectorWidthStorageKey,
  paletteCollapsed: workflowPaletteCollapsedStorageKey,
  inspectorCollapsed: workflowInspectorCollapsedStorageKey,
  maximized: workflowSidePanelMaximizedStorageKey
};

export function useSidePanelLayout(
  storageKeys: SidePanelLayoutStorageKeys = workflowSidePanelStorageKeys,
  options: SidePanelLayoutOptions = {}
) {
  const palettePresent = options.palettePresent ?? true;
  const layout = useStudioSidePanelLayout(storageKeys, {
    palettePresent,
    panelSelectors: workflowPanelSelectors,
    resizingBodyClassName: "wf-side-panel-resizing"
  });
  const editorBodyClassName = [
    "wf-editor-body",
    layout.paletteCollapsed ? "palette-collapsed" : "",
    layout.inspectorCollapsed ? "inspector-collapsed" : "",
    layout.maximizedSidePanel === "palette" ? "palette-maximized" : "",
    layout.maximizedSidePanel === "inspector" ? "inspector-maximized" : "",
    layout.phoneWidth ? "phone-layout" : "",
    layout.inspectorSheet ? "inspector-sheet" : ""
  ].filter(Boolean).join(" ");
  const editorBodyStyle: SidePanelEditorBodyStyle = {
    "--wf-palette-width": `${layout.paletteWidth}px`,
    "--wf-inspector-width": `${layout.inspectorWidth}px`
  };

  return {
    ...layout,
    editorBodyClassName,
    editorBodyStyle
  };
}
