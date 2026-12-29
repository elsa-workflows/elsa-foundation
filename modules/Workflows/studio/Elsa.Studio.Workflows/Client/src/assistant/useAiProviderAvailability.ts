import { useEffect, useState } from "react";
import type { StudioAssistantRegistry } from "@elsa-workflows/studio-sdk";

// Tracks whether the AI provider backing assistant surfaces is currently available, so provider-gated
// affordances (e.g. the "Risks" toolbar action) can disable themselves instead of opening a dock that
// can only report "The assistant is unavailable". Defaults to available until the host reports otherwise.
export function useAiProviderAvailability(ai: StudioAssistantRegistry): boolean {
  const [available, setAvailable] = useState(() => ai.providerAvailability.get());
  useEffect(() => ai.providerAvailability.subscribe(setAvailable), [ai]);
  return available;
}
