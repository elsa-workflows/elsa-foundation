import React from "react";
import type { StudioNavigationContribution } from "@elsa-workflows/studio-sdk";
import { useShellNavigationAccess } from "../navigation/useShellNavigationAccess";
import { AppearancePage } from "./AppearancePage";
import { observeFocusedContent } from "../focusedContentVisibility";
import {
  getSettingsSectionGroups,
  resolveSettingsPane,
  settingsAccessDeniedMessage,
  settingsEmptyMessage
} from "./settingsSections";
import "./settings.css";

export function SettingsRoute({
  path,
  navigation,
  enabledFeatures,
  renderSection
}: {
  path: string;
  navigation: StudioNavigationContribution[];
  enabledFeatures?: ReadonlySet<string> | readonly string[];
  renderSection: (section: StudioNavigationContribution) => React.ReactNode;
}) {
  const access = useShellNavigationAccess(enabledFeatures);
  const groups = getSettingsSectionGroups(navigation, access);
  const pane = resolveSettingsPane(path, groups, navigation);

  let content: React.ReactNode;
  if (pane.status === "empty") {
    content = <div className="empty-state">{settingsEmptyMessage}</div>;
  } else if (pane.status === "forbidden") {
    content = <div className="empty-state" role="status">{settingsAccessDeniedMessage}</div>;
  } else if (pane.section.id === "appearance") {
    content = <AppearancePage />;
  } else {
    content = renderSection(pane.section) ?? (
      <div className="empty-state">No Studio route is registered for {pane.section.path}.</div>
    );
  }

  return (
    <div ref={keepFocusVisible} className="settings-pane">{content}</div>
  );
}

function keepFocusVisible(pane: HTMLDivElement | null) {
  return pane ? observeFocusedContent(pane) : undefined;
}
