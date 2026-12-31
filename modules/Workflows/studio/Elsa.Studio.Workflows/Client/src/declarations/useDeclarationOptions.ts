import { useEffect, useMemo, useState } from "react";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { getActivityAuthoringCapabilities } from "../activity-definitions/activityDesignApi";
import type { ActivityAuthoringCapabilities } from "../activity-definitions/activityDefinitionTypes";
import { activatedStorageDrivers, findContractType, storageDriverLabel } from "../activity-definitions/contract/activityContractAuthoring";
import { listVariableTypeDescriptors } from "../expressions/expressionsApi";
import { descriptorAlias, friendlyTypeLabel } from "../workflow-model/workflowProperties";
import { collectionKinds, type CollectionKind, type VariableTypeDescriptor } from "../workflow-model/workflowTypes";

export interface DeclarationOption {
  value: string;
  label: string;
}

/** What a variable, input or output can be on this host. */
export interface DeclarationOptions {
  /** Null when the host's types are not known; the author then types the alias of one. */
  types: DeclarationOption[] | null;
  collectionKindsFor(alias: string): readonly CollectionKind[];
  /** The control for a default value of the type: text, number, checkbox, date, json or none. */
  editorFor(alias: string): string;
  storageFor(alias: string): DeclarationOption[];
  storageStatus: "loading" | "ready" | "unavailable";
}

/** Types come from Expressions; the storage and collections that fit them come from the authoring capabilities. */
export function useDeclarationOptions(context: StudioEndpointContext): DeclarationOptions {
  const [descriptors, setDescriptors] = useState<VariableTypeDescriptor[] | null>(null);
  const [authoring, setAuthoring] = useState<{ status: DeclarationOptions["storageStatus"]; capabilities?: ActivityAuthoringCapabilities }>({ status: "loading" });

  useEffect(() => {
    let cancelled = false;
    listVariableTypeDescriptors(context).then(
      loaded => { if (!cancelled) setDescriptors(loaded); },
      () => { if (!cancelled) setDescriptors([]); }
    );
    return () => { cancelled = true; };
  }, [context]);

  useEffect(() => {
    let cancelled = false;
    setAuthoring({ status: "loading" });
    getActivityAuthoringCapabilities(context).then(
      capabilities => { if (!cancelled) setAuthoring({ status: "ready", capabilities }); },
      () => { if (!cancelled) setAuthoring({ status: "unavailable" }); }
    );
    return () => { cancelled = true; };
  }, [context]);

  return useMemo(() => {
    const editors = new Map(descriptors?.map(descriptor => [descriptorAlias(descriptor), descriptor.defaultEditor?.trim() || "text"]));
    const { status, capabilities } = authoring;
    return {
      types: descriptors?.length
        ? descriptors.map(descriptor => {
            const alias = descriptorAlias(descriptor);
            return { value: alias, label: friendlyTypeLabel(descriptor.displayName, alias) };
          })
        : null,
      collectionKindsFor: alias => {
        const supported = findContractType(capabilities, alias)?.supportedCollectionKinds;
        return supported ? collectionKinds.filter(kind => supported.includes(kind)) : collectionKinds;
      },
      // A default entered before its type is known would be stored as text.
      editorFor: alias => descriptors ? editors.get(alias) ?? "text" : "none",
      storageFor: alias => {
        const type = findContractType(capabilities, alias);
        return type?.supportsDurability
          ? [...new Set(activatedStorageDrivers(type, capabilities))].sort().map(key => ({ value: key, label: storageDriverLabel(key) }))
          : [];
      },
      storageStatus: status
    };
  }, [authoring, descriptors]);
}
