# Nested activity structures

Ordinary nested activities declare their child shape on the activity class. The activity catalog carries that declaration to Studio, and the Workflows adapter uses it for authored navigation, generic collection editing, run-canvas slot badges, and executable inspection; activity implementations should not add their own navigation code.

## Declare the structure

Put `[ActivityStructure]` on the activity class and add one `[ActivityChildSlot]` per slot. Both attributes live in `Elsa.Activities.Runtime.Core.Attributes`. `[ActivityStructure]` names the structure kind and its schema version. Its optional `Mode` (default `generic`) selects the designer for the children, and `SupportsScopedVariables` says whether the structure opens a variable scope.

## Declare fixed slots

A fixed slot is a named child property. `If` declares two:

```csharp
[ActivityStructure("elsa.if.structure", "1.0.0")]
[ActivityChildSlot("If.Then", "then", "Then", ActivityChildSlotCardinalities.Single)]
[ActivityChildSlot("If.Else", "else", "Else", ActivityChildSlotCardinalities.Single)]
public sealed class If : StructuralActivity, IRuntimeStructuralActivity, IRuntimeActivityChildCompletionHandler
```

The arguments are the slot name, the authored payload property, the display name and the cardinality. The slot name is the executable wire-slot name. The cardinality says whether the property holds one child (`Single`) or an array (`Many`). A `Many` slot is still one named slot; the activities in it keep their order.

## Declare collection-backed slots

Set the collection properties when each child is stored inside an item of a collection. The slot-name template must contain exactly one placeholder, named after the label property. `Parallel` declares its branches this way:

```csharp
[ActivityStructure("elsa.parallel.structure", "1.0.0")]
[ActivityChildSlot(
    "Parallel.Branch",
    "branches",
    "Branches",
    ActivityChildSlotCardinalities.Single,
    CollectionProperty = "branches",
    ChildProperty = "activity",
    LabelProperty = "name",
    SlotNameTemplate = "Parallel.Branch[{name}]")]
```

For `Parallel.Branch[Review]`, the adapter reads `Review` as the item label and maps the pinned child to `branches[].activity`. `ItemIdProperty` gives each item a stable identity. With both `ItemIdProperty` and `ConditionProperty` set, the shared collection editor also offers a per-item condition and Move up/down. Executable reconstruction never fabricates either value. The shared collection editor can then handle ordinary collection items without a custom designer.

## How the declaration reaches Studio

When a CLR activity is reconciled into the catalog, the two attributes become one structure design facet. Its payload has four members: `mode`, `supportsScopedVariables`, `slots` (one descriptor per `[ActivityChildSlot]`, with camel-cased names) and `initialPayload`. `initialPayload` starts each slot property empty: `null` for a single fixed slot and `[]` for a `Many` slot or a collection. A `flowchart` structure also gets empty connections, start node and metadata members.

The authoring catalog returns that payload as the activity's `containerStructure`, with the kind and schema version on `authoringTemplate.structure`, and Studio reads it from there.

Studio code and tests can build the same descriptors in TypeScript with `fixedStructureSlot` and `collectionStructureSlot` from `structureDesign.ts` in the Workflows module. These helpers only type-check a descriptor and return it unchanged. They do not register anything.

## Validation and executable behavior

Studio validates the structure descriptors as one contract when it reads them. Incomplete collection metadata, a collection slot without `single` cardinality, one property used by both a fixed and a collection slot, repeated/missing placeholders, duplicate names or physical addresses, and templates that can match the same wire name invalidate the declaration rather than silently dropping individual slots. Keep templates disjoint and labels stable enough for the executable wire contract.

When adapting pinned executable data, child properties are initialized empty before wire slots are applied, so template defaults cannot add children or branches that were not in the executable. If a pinned slot is unmatched, ambiguous, or contains too many children for a `single` descriptor, or the live catalog has no valid declaration or a different structure kind, navigation uses an in-memory read-only projection of the exact wire slots and all their children. This projection is not serialized into the workflow or execution material. The Executable Inspector reports the affected wire slot and the reason the live catalog declaration could not be used.

Add or extend `executableGraph.test.ts` coverage when introducing a structure declaration. The shared conformance assertion in `executableStructureConformance.ts` verifies slot entry through both the Run canvas and Executable Inspector. Cover at least one populated slot and an empty slot; collection structures should also cover unusual labels and nested containers. Compensation scopes retain their specialized paired-step projection and should use the existing compensation tests rather than replacing that behavior with a generic designer.

Use a custom designer only when an activity has genuinely custom interaction or rendering semantics that the generic fixed/collection editor cannot express. It should still expose the shared child-slot contract where navigation is needed.
