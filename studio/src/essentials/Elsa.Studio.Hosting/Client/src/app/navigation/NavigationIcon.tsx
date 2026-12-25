import React from "react";
import { SquareDashed } from "lucide-react";
import type { StudioNavigationContribution } from "@elsa-workflows/studio-sdk";

export function NavigationIcon({ item, size }: { item: StudioNavigationContribution; size: number }) {
  const Icon = item.icon ?? SquareDashed;
  return <Icon size={size} />;
}
