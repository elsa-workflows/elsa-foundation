import { StudioRadioGroup } from "@elsa-workflows/studio-ui";
import { SearchablePicker } from "../shared/SearchablePicker";
import type { ArgumentType } from "../workflow-model/workflowTypes";
import { collectionKindLabels, describeType } from "./declarations";
import type { DeclarationOptions } from "./useDeclarationOptions";

/** The type and whether there is one value of it or a collection, as one choice: "List of String". */
export function TypeField({ type, options, onChange }: {
  type: ArgumentType;
  options: DeclarationOptions;
  onChange(type: ArgumentType): void;
}) {
  const { types } = options;
  const kinds = options.collectionKindsFor(type.alias);
  const choicesFor = (search: string) => types
    ? types.filter(option => option.label.toLowerCase().includes(search.toLowerCase()))
    : search ? [{ value: search, label: search }] : [];
  const searchLabel = types ? "Search types" : "Type name";

  return <SearchablePicker label="Type" text={describeType(type, options)} dialogLabel="Choose a type" searchLabel={searchLabel} listLabel="Types"
    value={type.alias} choicesFor={choicesFor}
    header={kinds.length > 1 ? <StudioRadioGroup inline label="One value or a collection" value={type.collectionKind}
      options={kinds.map(kind => ({ value: kind, label: collectionKindLabels[kind] }))}
      onChange={collectionKind => onChange({ ...type, collectionKind })} /> : null}
    noteFor={search => types && choicesFor(search).length === 0 ? "No type with that name." : null}
    onChoose={({ value: alias }) => {
      const supported = options.collectionKindsFor(alias);
      onChange({ alias, collectionKind: supported.includes(type.collectionKind) ? type.collectionKind : supported[0] ?? "Single" });
    }} />;
}
