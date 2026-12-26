import { Fragment, forwardRef, useEffect, useId, useImperativeHandle, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { AlertTriangle, ChevronDown, ChevronRight } from "lucide-react";
import { AdvancedSection, StudioButton, StudioField } from "@elsa-workflows/studio-ui";
import type { StudioActivityPropertyEditorContribution, StudioExpressionDescriptor } from "@elsa-workflows/studio-sdk";
import type {
  ActivityAuthoringCapabilities,
  ActivityContract,
  ActivityContractTypeCapability,
  ActivityInputContract,
  ActivityOutcomeContract,
  ActivityOutputContract
} from "../activityDefinitionTypes";
import { classifyBreakingContractTransition, type ActivityContractMember, type ActivityContractMemberKind, type ChangedReferenceKey } from "./activityContractComparison";
import {
  activatedStorageDrivers,
  authorableContractTypes,
  createInputContract,
  createOutcomeContract,
  createOutputContract,
  defaultMode,
  findContractType,
  isContractTypeSelectionAuthorable,
  memoryOnlyNote,
  parseLiteralDefault,
  parseNumberDefault,
  renameMember,
  selectTypeForMember,
  serializeDefaultValue,
  storageDriverLabel
} from "./activityContractAuthoring";
import { getDialogs } from "../../shared/dialogs";
import { WorkflowPropertyActionsCell, WorkflowPropertySection } from "../../editor/WorkflowPropertiesView";
import "./activityContractEditor.css";

type ValueMember = ActivityInputContract | ActivityOutputContract;

const isValueMember = (member: ActivityContractMember): member is ValueMember => "type" in member;
const isInput = (member: ActivityContractMember): member is ActivityInputContract => "default" in member;

/** Resolves to false when the user keeps the published member as it is. */
type ChangeMember<T> = (next: T) => Promise<boolean>;

const memberKindText = {
  input: { title: "Inputs", description: "Define the values this activity receives.", headers: ["Name", "Type", "Collection", "Default", "Required"] },
  output: { title: "Outputs", description: "Define the values this activity returns.", headers: ["Name", "Type", "Collection", "Required"] },
  outcome: { title: "Outcomes", description: "Define the completion paths callers can follow.", headers: ["Name", "Emitted"] }
};

export type ActivityDefinitionContractEditorHandle = {
  revealMember(referenceKey: string, focus?: boolean): void;
};

type ActivityDefinitionContractEditorProps = {
  memberKind: ActivityContractMemberKind;
  contract: ActivityContract;
  baselineContract?: ActivityContract;
  capabilities?: ActivityAuthoringCapabilities;
  expressions: StudioExpressionDescriptor[];
  propertyEditors?: StudioActivityPropertyEditorContribution[];
  providerRequiredOutcomes: ActivityOutcomeContract[];
  sourceVersionId?: string | null;
  baselineUnavailable: boolean;
  readOnly: boolean;
  capabilitiesUnavailable: boolean;
  renderOutputValue?(output: ActivityOutputContract): ReactNode;
  onChange(contract: ActivityContract, changedKey?: ChangedReferenceKey): void;
  onLocalValidityChange(valid: boolean): void;
};

/** The inputs, outputs or outcomes of a reusable activity: one editable row each, with the rest of its settings below it. */
export const ActivityDefinitionContractEditor = forwardRef<ActivityDefinitionContractEditorHandle, ActivityDefinitionContractEditorProps>(function ActivityDefinitionContractEditor({
  memberKind,
  contract,
  baselineContract,
  capabilities,
  expressions,
  propertyEditors = [],
  providerRequiredOutcomes,
  sourceVersionId,
  baselineUnavailable,
  readOnly,
  capabilitiesUnavailable,
  renderOutputValue,
  onChange,
  onLocalValidityChange
}, ref) {
  const [creating, setCreating] = useState(false);
  const [invalidDefaults, setInvalidDefaults] = useState<ReadonlySet<string>>(() => new Set());
  const [selectedKey, setSelectedKey] = useState<string | null>(null);
  const editorRef = useRef<HTMLElement>(null);
  const focusNameOf = useRef<string | null>(null);
  const focusDetailsOf = useRef<string | null>(null);
  const confirmedKeys = useRef(new Set<string>());
  const asking = useRef(false);
  const rowKeys = useRef(new Map<string, string>());
  const latestContract = useRef(contract);
  latestContract.current = contract;

  const members: ActivityContractMember[] = contract[`${memberKind}s`];
  const { title, description, headers } = memberKindText[memberKind];
  const categories = [...new Set([...contract.inputs, ...contract.outputs].flatMap(member => member.category?.trim() || []))].sort();
  const authorableTypes = useMemo(() => authorableContractTypes(capabilities), [capabilities]);
  const expressionChoices = useMemo(() => expressions.filter(descriptor => descriptor.editingMode !== "literal"), [expressions]);
  const canAdd = !readOnly && !capabilitiesUnavailable && Boolean(capabilities) && (memberKind === "outcome" || authorableTypes.length > 0);
  const locked = readOnly || capabilitiesUnavailable;

  useEffect(() => onLocalValidityChange(invalidDefaults.size === 0), [invalidDefaults, onLocalValidityChange]);
  useEffect(() => () => onLocalValidityChange(true), [onLocalValidityChange]);

  const findMemberElement = (tag: "tr" | "section", referenceKey: string) =>
    [...editorRef.current?.querySelectorAll<HTMLElement>(`${tag}[data-contract-reference-key]`) ?? []].find(element => element.dataset.contractReferenceKey === referenceKey);
  const focusDetails = (referenceKey: string) => {
    const details = findMemberElement("section", referenceKey);
    details?.focus({ preventScroll: true });
    details?.scrollIntoView?.({ block: "nearest" });
  };

  useLayoutEffect(() => {
    if (focusNameOf.current) {
      const name = findMemberElement("tr", focusNameOf.current)?.querySelector<HTMLInputElement>("[data-contract-field='name']");
      if (name) {
        focusNameOf.current = null;
        name.focus();
      }
    }
    if (focusDetailsOf.current && focusDetailsOf.current === selectedKey) {
      focusDetailsOf.current = null;
      focusDetails(selectedKey);
    }
  }, [contract, selectedKey]);

  useImperativeHandle(ref, () => ({
    revealMember(referenceKey, focus = false) {
      if (!members.some(member => member.referenceKey === referenceKey)) return;
      if (focus && referenceKey === selectedKey) focusDetails(referenceKey);
      else focusDetailsOf.current = focus ? referenceKey : null;
      setSelectedKey(referenceKey);
    }
  }), [members, selectedKey]);

  const changeMembers = (update: (members: ActivityContractMember[]) => ActivityContractMember[], changedKey?: ChangedReferenceKey) =>
    onChange({ ...latestContract.current, [`${memberKind}s`]: update(latestContract.current[`${memberKind}s`]) }, changedKey);

  const setDefaultValidity = (referenceKey: string, valid: boolean) => setInvalidDefaults(current => {
    if (current.has(referenceKey) !== valid) return current;
    const next = new Set(current);
    if (valid) next.delete(referenceKey);
    else next.add(referenceKey);
    return next;
  });

  const isPublished = (member: ActivityContractMember) => Boolean(sourceVersionId)
    && (!baselineContract || baselineContract[`${memberKind}s`].some(candidate => candidate.referenceKey === member.referenceKey));

  const ask = async (message: string, confirmLabel: string) => {
    if (asking.current) return false;
    asking.current = true;
    try {
      return await getDialogs().confirm({ message, confirmLabel, tone: "danger" });
    } finally {
      asking.current = false;
    }
  };

  /** One question per published member: a user who has agreed to break callers doesn't decide it again with the next change. */
  const needsConfirmation = (member: ActivityContractMember) => isPublished(member) && !confirmedKeys.current.has(member.referenceKey);
  const confirmChange = async (member: ActivityContractMember) => {
    const confirmed = await ask(`Change the published ${memberKind} "${member.name}"? Workflows that use it may need an update when they move to the new version.`, `Change ${memberKind}`);
    if (confirmed) confirmedKeys.current.add(member.referenceKey);
    return confirmed;
  };

  const changeMember = async <T extends ActivityContractMember>(member: T, next: T) => {
    if (classifyBreakingContractTransition(memberKind, member, next).length > 0 && needsConfirmation(member) && !await confirmChange(member)) return false;
    changeMembers(current => current.map(item => item.referenceKey === member.referenceKey ? next : item));
    return true;
  };

  const rowKey = (referenceKey: string) => rowKeys.current.get(referenceKey) ?? referenceKey;

  const changeReferenceKey = async (member: ActivityContractMember, referenceKey: string) => {
    if (needsConfirmation(member) && !await confirmChange(member)) return false;
    // The row stays the same one, so that its open sections and its focus survive the new key.
    rowKeys.current.set(referenceKey, rowKey(member.referenceKey));
    changeMembers(current => current.map(item => item.referenceKey === member.referenceKey ? { ...item, referenceKey } : item), { kind: memberKind, from: member.referenceKey, to: referenceKey });
    setSelectedKey(referenceKey);
    return true;
  };

  const removeMember = async (member: ActivityContractMember) => {
    if (isPublished(member) && !await ask(`Remove the published ${memberKind} "${member.name}"? Workflows that use it need an update when they move to the new version.`, `Remove ${memberKind}`)) return;
    changeMembers(current => current.filter(item => item.referenceKey !== member.referenceKey));
  };

  const closeCreateForm = () => {
    setCreating(false);
    editorRef.current?.querySelector<HTMLButtonElement>(".wf-properties-add")?.focus();
  };

  const addMember = (name: string) => {
    if (!canAdd || !capabilities) return;
    const member = memberKind === "input" ? createInputContract(name, contract, capabilities)
      : memberKind === "output" ? createOutputContract(name, contract, capabilities)
        : createOutcomeContract(name, contract);
    if (!member) return;
    focusNameOf.current = member.referenceKey;
    setSelectedKey(member.referenceKey);
    setCreating(false);
    changeMembers(current => [...current, member]);
  };

  const renderDetails = (member: ActivityContractMember, index: number) => {
    const change = (next: ActivityContractMember) => changeMember(member, next);
    const keyField = <CommittedTextField label="Reference key" field="referenceKey" value={member.referenceKey}
      readOnly={locked || isProviderRequired(member)}
      description="Saved values refer to this key. Change it only to match a key that is already in use."
      validate={key => members.some(item => item !== member && item.referenceKey === key) ? `Another ${memberKind} uses this key.` : null}
      onCommit={key => changeReferenceKey(member, key)} />;
    const type = isValueMember(member) ? findContractType(capabilities, member.type.alias) : undefined;
    return <section className="ad-contract-member-details" hidden={member.referenceKey !== selectedKey} data-contract-selected={member.referenceKey === selectedKey ? "true" : undefined}
      aria-label={`${member.name} details`} data-contract-kind={memberKind} data-contract-index={index} data-contract-reference-key={member.referenceKey} tabIndex={-1}>
      {isValueMember(member) && capabilities && !isContractTypeSelectionAuthorable(type, member.type.collectionKind, member.storageDriverKey, capabilities)
        ? <div className="ad-inline-error" role="alert"><AlertTriangle size={17} aria-hidden /><span>The type <code>{member.type.alias}</code> can't be used here with this collection and storage. Choose another one.</span></div> : null}
      {memberKind === "output" ? renderOutputValue?.(member as ActivityOutputContract) : null}
      <div className="ad-contract-fields">
        {isInput(member) ? <DefaultEditor member={member} type={type} expressions={expressionChoices} readOnly={locked}
          onValidityChange={setDefaultValidity} onChange={change} /> : null}
        <StudioField className="ad-contract-description" label="Description"><textarea data-contract-field="description" value={member.description ?? ""} onChange={event => void change({ ...member, description: event.target.value || null })} disabled={locked} rows={2} /></StudioField>
        {isValueMember(member) ? <PresentationFields member={member} categories={categories} readOnly={locked} onChange={change} /> : null}
      </div>
      <AdvancedSection label="Advanced"><div className="ad-contract-fields">
        {isValueMember(member) ? <>
          <StorageField member={member} type={type} capabilities={capabilities} readOnly={locked} onChange={change} />
          <EditorHintField member={member} type={type} propertyEditors={propertyEditors} readOnly={locked} onChange={change} />
          <StudioField label="Order"><input data-contract-field="order" type="number" value={member.order ?? 0} onChange={event => void change({ ...member, order: Number(event.target.value) })} disabled={locked} /></StudioField>
        </> : null}
        {keyField}
      </div></AdvancedSection>
    </section>;
  };

  const isProviderRequired = (member: ActivityContractMember) => memberKind === "outcome" && providerRequiredOutcomes.some(outcome => outcome.referenceKey === member.referenceKey);

  const renderCells = (member: ActivityContractMember) => {
    if (!isValueMember(member)) return <td data-label="Emitted" className="wf-properties-cell-center">
      <input data-contract-field="isEmitted" type="checkbox" aria-label={`${member.name} emitted`} checked={member.isEmitted}
        onChange={event => void changeMember(member, { ...member, isEmitted: event.target.checked })} disabled={locked || isProviderRequired(member)} />
    </td>;
    const hasDefault = isInput(member) && member.default !== null;
    return <>
      <td data-label="Type"><TypeField member={member} capabilities={capabilities} authorableTypes={authorableTypes} readOnly={locked} onChange={next => changeMember(member, next)} /></td>
      <td data-label="Collection"><CollectionField member={member} type={findContractType(capabilities, member.type.alias)} readOnly={locked} onChange={next => changeMember(member, next)} /></td>
      {isInput(member) ? <td data-label="Default"><span className="ad-contract-default-summary">{defaultSummary(member.default)}</span>
        {invalidDefaults.has(member.referenceKey) ? <span className="ad-contract-default-status">Needs a correction</span> : null}</td> : null}
      <td data-label="Required" className="wf-properties-cell-center"><input data-contract-field="isRequired" type="checkbox" aria-label={`${member.name} required`}
        title={hasDefault ? "An input with a default is optional." : undefined} checked={member.isRequired}
        onChange={event => void changeMember(member, { ...member, isRequired: event.target.checked })} disabled={locked || (hasDefault && !member.isRequired)} /></td>
    </>;
  };

  return <section ref={editorRef} className={`ad-contract-editor is-${memberKind}`} aria-label={`${title} editor`} tabIndex={-1}>
    {capabilitiesUnavailable ? <div className="ad-inline-error" role="alert"><span>The available types can't be loaded, so nothing can be changed here now.</span></div>
      : capabilities && authorableTypes.length === 0 ? <div className="ad-inline-error" role="alert">This server offers no types for inputs and outputs, so none can be added.</div> : null}
    {sourceVersionId && baselineUnavailable ? <div className="ad-contract-baseline-warning" role="alert"><AlertTriangle size={16} aria-hidden /><span>The published version can't be loaded, so Studio can't tell which changes affect workflows that use it.</span></div> : null}
    <WorkflowPropertySection
      className="wf-arguments-section"
      title={title}
      description={description}
      addLabel={`Add ${memberKind}`}
      addDisabled={!canAdd}
      emptyLabel={`No ${title.toLowerCase()} defined.`}
      headers={headers}
      isEmpty={members.length === 0 && !creating}
      onAdd={() => setCreating(true)}
    >
      {members.map((member, index) => {
        const { referenceKey, name } = member;
        const selected = referenceKey === selectedKey;
        return <Fragment key={rowKey(referenceKey)}>
          <tr data-contract-row-kind={memberKind} data-contract-kind={memberKind} data-contract-index={index} data-contract-reference-key={referenceKey}>
            <td data-label="Name"><CommittedTextField label="Name" field="name" value={name} readOnly={locked || isProviderRequired(member)} onCommit={next => changeMember(member, renameMember(member, next))} /></td>
            {renderCells(member)}
            <WorkflowPropertyActionsCell removeLabel={isProviderRequired(member) ? undefined : `Remove ${memberKind} ${name}`} disabled={readOnly} onRemove={() => void removeMember(member)}>
              <button type="button" className="ad-contract-details-toggle" aria-label={`${selected ? "Hide" : "Show"} ${memberKind} details for ${name}`} aria-expanded={selected}
                data-member-kind={memberKind} data-member-reference-key={referenceKey} onClick={() => setSelectedKey(selected ? null : referenceKey)}>{selected ? <ChevronDown size={14} aria-hidden /> : <ChevronRight size={14} aria-hidden />}</button>
            </WorkflowPropertyActionsCell>
          </tr>
          <tr hidden={!selected} className="ad-contract-detail-row"><td colSpan={headers.length + 1}>{renderDetails(member, index)}</td></tr>
        </Fragment>;
      })}
      {creating ? <tr><td colSpan={headers.length + 1}><CreateMemberForm kind={memberKind} disabled={!canAdd} onAdd={addMember} onCancel={closeCreateForm} /></td></tr> : null}
    </WorkflowPropertySection>
  </section>;
});

function CreateMemberForm({ kind, disabled, onAdd, onCancel }: { kind: ActivityContractMemberKind; disabled: boolean; onAdd(name: string): void; onCancel(): void }) {
  const [name, setName] = useState("");
  const canAdd = !disabled && Boolean(name.trim());
  return <form className="ad-contract-create-form" onSubmit={event => { event.preventDefault(); if (canAdd) onAdd(name.trim()); }} onKeyDown={event => {
    if (event.key !== "Escape") return;
    event.preventDefault();
    onCancel();
  }}>
    <StudioField label={`${kind.charAt(0).toUpperCase()}${kind.slice(1)} name`}><input autoFocus value={name} onChange={event => setName(event.target.value)} required /></StudioField>
    <StudioButton type="submit" variant="primary" disabled={!canAdd}>Add {kind}</StudioButton>
    <StudioButton onClick={onCancel}>Cancel</StudioButton>
  </form>;
}

function TypeField<T extends ValueMember>({ member, capabilities, authorableTypes, readOnly, onChange }: {
  member: T;
  capabilities?: ActivityAuthoringCapabilities;
  authorableTypes: ActivityContractTypeCapability[];
  readOnly: boolean;
  onChange: ChangeMember<T>;
}) {
  const known = authorableTypes.some(type => type.alias === member.type.alias);
  return <StudioField label="Type"><select aria-label="Type" data-contract-field="type.alias" value={member.type.alias} onChange={event => {
    const type = authorableTypes.find(candidate => candidate.alias === event.target.value);
    if (type && capabilities) void onChange(selectTypeForMember(member, type, capabilities));
  }} disabled={readOnly || authorableTypes.length === 0}>
    {!known ? <option value={member.type.alias} disabled>{member.type.alias} · unavailable</option> : null}
    {authorableTypes.map(type => <option key={type.alias} value={type.alias}>{type.displayName}</option>)}
  </select></StudioField>;
}

function CollectionField<T extends ValueMember>({ member, type, readOnly, onChange }: {
  member: T;
  type?: ActivityContractTypeCapability;
  readOnly: boolean;
  onChange: ChangeMember<T>;
}) {
  const kinds = type?.supportedCollectionKinds ?? [member.type.collectionKind];
  return <StudioField label="Collection"><select aria-label="Collection" data-contract-field="type.collectionKind" value={member.type.collectionKind}
    onChange={event => void onChange({ ...member, type: { ...member.type, collectionKind: event.target.value } })} disabled={readOnly}>
    {!kinds.includes(member.type.collectionKind) ? <option value={member.type.collectionKind} disabled>{member.type.collectionKind} · unavailable</option> : null}
    {kinds.map(kind => <option key={kind} value={kind}>{kind}</option>)}
  </select></StudioField>;
}

function StorageField<T extends ValueMember>({ member, type, capabilities, readOnly, onChange }: {
  member: T;
  type?: ActivityContractTypeCapability;
  capabilities?: ActivityAuthoringCapabilities;
  readOnly: boolean;
  onChange: ChangeMember<T>;
}) {
  const drivers = activatedStorageDrivers(type, capabilities);
  const available = drivers.includes(member.storageDriverKey);
  return <StudioField label="Storage" description={memoryOnlyNote(member.storageDriverKey, isInput(member) ? "input" : "output")}><select data-contract-field="storageDriverKey" value={member.storageDriverKey}
    onChange={event => void onChange({ ...member, storageDriverKey: event.target.value })} disabled={readOnly || drivers.length === 0}>
    {!available ? <option value={member.storageDriverKey} disabled>{member.storageDriverKey ? storageDriverLabel(member.storageDriverKey) : "None"} · unavailable</option> : null}
    {drivers.map(driver => <option key={driver} value={driver}>{storageDriverLabel(driver)}</option>)}
  </select></StudioField>;
}

function PresentationFields<T extends ValueMember>({ member, categories, readOnly, onChange }: { member: T; categories: string[]; readOnly: boolean; onChange: ChangeMember<T> }) {
  const categoryListId = useId();
  return <>
    <StudioField label="Display name"><input data-contract-field="displayName" value={member.displayName ?? ""} placeholder={member.name} onChange={event => void onChange({ ...member, displayName: event.target.value || null })} disabled={readOnly} /></StudioField>
    <StudioField label="Category"><input data-contract-field="category" list={categoryListId} value={member.category ?? ""} onChange={event => void onChange({ ...member, category: event.target.value || null })} disabled={readOnly} /></StudioField>
    <datalist id={categoryListId}>{categories.map(category => <option key={category} value={category} />)}</datalist>
  </>;
}

function EditorHintField<T extends ValueMember>({ member, type, propertyEditors, readOnly, onChange }: {
  member: T;
  type?: ActivityContractTypeCapability;
  propertyEditors: StudioActivityPropertyEditorContribution[];
  readOnly: boolean;
  onChange: ChangeMember<T>;
}) {
  const hints = new Map(propertyEditors.flatMap(editor => editor.authoringUiHints ?? [])
    .filter(hint => (!hint.defaultEditors || (type && hint.defaultEditors.includes(type.defaultEditor.toLowerCase()))) &&
      (!hint.collectionKinds || hint.collectionKinds.includes(member.type.collectionKind)))
    .map(hint => [hint.value, hint.label]));
  const current = member.uiHint ?? "";
  return <StudioField label="Editor"><select data-contract-field="uiHint" value={current} onChange={event => void onChange({ ...member, uiHint: event.target.value || null })} disabled={readOnly}>
    <option value="">Automatic (by type)</option>
    {current && !hints.has(current) ? <option value={current}>{current} · not installed</option> : null}
    {[...hints].map(([value, label]) => <option key={value} value={value}>{label}</option>)}
  </select></StudioField>;
}

function defaultSummary(value: ActivityInputContract["default"]) {
  if (!value) return "None";
  return defaultMode(value) === "expression" ? value.syntax : typeof value.value === "string" ? value.value || "Empty text" : JSON.stringify(value.value);
}

function DefaultEditor({ member, type, expressions, readOnly, onValidityChange, onChange }: {
  member: ActivityInputContract;
  type?: ActivityContractTypeCapability;
  expressions: StudioExpressionDescriptor[];
  readOnly: boolean;
  onValidityChange(referenceKey: string, valid: boolean): void;
  onChange: ChangeMember<ActivityInputContract>;
}) {
  const value = member.default;
  const mode = defaultMode(value);
  const primitiveEditor = primitiveDefaultEditor(type, member.type.collectionKind);
  const usesJson = primitiveEditor === null || (mode === "literal" && value?.value !== null && typeof value?.value !== primitiveValueTypes[primitiveEditor]);
  const change = (next: ActivityInputContract["default"]) => onChange({ ...member, default: next, isRequired: next === null && member.isRequired });
  const changeLiteral = (literal: unknown) => change({ ...(mode === "literal" ? value : {}), syntax: "Literal", value: literal });
  const initialLiteral = () => primitiveEditor ? { string: "", number: 0, boolean: false }[primitiveValueTypes[primitiveEditor]]
    : member.type.collectionKind === "Dictionary" ? {} : ["Array", "List", "HashSet"].includes(member.type.collectionKind) ? [] : "";

  return <>
    <StudioField label="Default"><select data-contract-field="default" value={mode === "literal" && value?.value === null ? "null" : mode} onChange={event => {
      const next = event.target.value;
      if (next === "none") void change(null);
      else if (next === "expression") void change({ syntax: expressions[0].type, value: "" });
      else void changeLiteral(next === "null" ? null : initialLiteral());
    }} disabled={readOnly}>
      <option value="none">None</option>
      <option value="literal">{usesJson ? "Value (JSON)" : "Value"}</option>
      <option value="null">Null</option>
      <option value="expression" disabled={expressions.length === 0 && mode !== "expression"}>Expression</option>
    </select></StudioField>
    {mode === "expression" && value ? <ExpressionDefaultFields value={value} expressions={expressions} readOnly={readOnly} onChange={change} />
      : mode === "none" || value?.value === null ? null
        : usesJson ? <ParsedDefaultField referenceKey={member.referenceKey} label="Default value (JSON)" multiline value={value?.value} format={serializeDefaultValue} parse={parseLiteralDefault} readOnly={readOnly} onValidityChange={onValidityChange} onChange={changeLiteral} />
          : primitiveEditor === "number" ? <ParsedDefaultField referenceKey={member.referenceKey} label="Default value" value={value?.value} format={String} parse={parseNumberDefault} readOnly={readOnly} onValidityChange={onValidityChange} onChange={changeLiteral} />
            : <StudioField label="Default value">{primitiveEditor === "boolean"
              ? <select data-contract-field="default.value" value={String(value?.value)} onChange={event => void changeLiteral(event.target.value === "true")} disabled={readOnly}><option value="true">True</option><option value="false">False</option></select>
              : <input data-contract-field="default.value" value={String(value?.value)} onChange={event => void changeLiteral(event.target.value)} disabled={readOnly} />}</StudioField>}
  </>;
}

const primitiveValueTypes = { text: "string", number: "number", boolean: "boolean" } as const;

function primitiveDefaultEditor(type: ActivityContractTypeCapability | undefined, collectionKind: string): keyof typeof primitiveValueTypes | null {
  if (!type || collectionKind !== "Single") return null;
  const editor = type.defaultEditor.trim().toLowerCase();
  return editor === "text" || editor === "number" ? editor : ["checkbox", "boolean", "bool"].includes(editor) ? "boolean" : null;
}

/** Text that stays as typed while it does not parse, or parses to the value that is already saved. */
function ParsedDefaultField({ referenceKey, label, multiline, value, format, parse, readOnly, onValidityChange, onChange }: {
  referenceKey: string;
  label: string;
  multiline?: boolean;
  value: unknown;
  format(value: unknown): string;
  parse: typeof parseLiteralDefault;
  readOnly: boolean;
  onValidityChange(referenceKey: string, valid: boolean): void;
  onChange(value: unknown): Promise<boolean>;
}) {
  const [text, setText] = useState(() => format(value));
  const [error, setError] = useState<string | null>(null);
  const saved = JSON.stringify(value);
  useEffect(() => {
    const parsed = parse(text);
    if (parsed.ok && JSON.stringify(parsed.value) === saved) return;
    setText(format(value));
    setError(null);
  }, [saved]);
  const invalid = error !== null;
  useLayoutEffect(() => {
    if (!invalid) return;
    onValidityChange(referenceKey, false);
    // An undo can take the field away, and the error with it.
    return () => onValidityChange(referenceKey, true);
  }, [invalid, referenceKey]);
  const update = async (next: string) => {
    setText(next);
    const parsed = parse(next);
    setError(parsed.ok ? null : parsed.error);
    if (parsed.ok && !await onChange(parsed.value)) setText(format(value));
  };
  const field = { "data-contract-field": "default.value", value: text, disabled: readOnly };
  return <StudioField label={label} error={error} errorRole="alert">{multiline
    ? <textarea {...field} rows={3} onChange={event => void update(event.target.value)} />
    : <input {...field} inputMode="decimal" onChange={event => void update(event.target.value)} />}</StudioField>;
}

function ExpressionDefaultFields({ value, expressions, readOnly, onChange }: {
  value: NonNullable<ActivityInputContract["default"]>;
  expressions: StudioExpressionDescriptor[];
  readOnly: boolean;
  onChange(value: NonNullable<ActivityInputContract["default"]>): Promise<boolean>;
}) {
  const known = expressions.some(expression => expression.type === value.syntax);
  return <>
    <StudioField label="Expression language"><select data-contract-field="default.syntax" value={value.syntax} onChange={event => void onChange({ ...value, syntax: event.target.value })} disabled={readOnly || expressions.length === 0}>
      {!known ? <option value={value.syntax} disabled>{value.syntax} · unavailable</option> : null}
      {expressions.map(expression => <option key={expression.type} value={expression.type}>{expression.displayName || expression.type}</option>)}
    </select></StudioField>
    <StudioField className="ad-contract-description" label="Default expression"><textarea data-contract-field="default.value" value={typeof value.value === "string" ? value.value : serializeDefaultValue(value.value)} onChange={event => void onChange({ ...value, value: event.target.value })} rows={3} disabled={readOnly || !known} /></StudioField>
  </>;
}

/** Text that is saved when the field is left or Enter is pressed, because a half-typed name or key means something else. */
function CommittedTextField({ label, field, value, description, readOnly, validate, onCommit }: {
  label: string;
  field: string;
  value: string;
  description?: string;
  readOnly: boolean;
  validate?(text: string): string | null;
  onCommit(text: string): Promise<boolean>;
}) {
  const [text, setText] = useState(value);
  useEffect(() => setText(value), [value]);
  const trimmed = text.trim();
  const error = !trimmed ? `Enter a ${label.toLowerCase()}.` : validate?.(trimmed) ?? null;
  const commit = async () => {
    if (error || trimmed === value || !await onCommit(trimmed)) setText(value);
  };
  return <StudioField label={label} description={description} error={error} errorRole="alert"><input aria-label={label} data-contract-field={field} value={text} disabled={readOnly}
    onChange={event => setText(event.target.value)} onBlur={() => void commit()} onKeyDown={event => {
      if (event.key !== "Enter") return;
      event.preventDefault();
      void commit();
    }} /></StudioField>;
}
