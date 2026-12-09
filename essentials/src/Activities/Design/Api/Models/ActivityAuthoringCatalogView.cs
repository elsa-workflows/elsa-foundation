using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Primitives.Models;

namespace Elsa.Activities.Design.Api.Models;

public sealed record ActivityAuthoringCatalogView(IReadOnlyCollection<ActivityAuthoringDescriptorView> Activities);

public sealed record ActivityAuthoringDescriptorView(
    string ActivityVersionId,
    string ActivityTypeKey,
    string Version,
    string DisplayName,
    string? Category,
    string? Description,
    string ExecutionType,
    bool Available,
    string? AvailabilityReason,
    IReadOnlyCollection<ActivityInputDescriptorView> Inputs,
    IReadOnlyCollection<ActivityOutputDescriptorView> Outputs,
    IReadOnlyCollection<ActivityPortDescriptorView> Ports,
    JsonElement? ContainerStructure,
    ActivityAuthoringTemplateView AuthoringTemplate,
    ActivityAuthoringIntrinsicView? Intrinsic = null,
    ActivityAuthoringProvenanceView? Provenance = null,
    /// <summary>
    /// Optional designer icon from <c>[Activity(Icon)]</c>: a lucide name, <c>asset:package/path</c>,
    /// or <c>ext:name</c>. Null when the activity does not declare one or the value was unsafe.
    /// </summary>
    string? IconName = null)
{
    /// <summary>Portable authoring facets, including collection-derived outcome rules; never runtime admission rules.</summary>
    public IReadOnlyCollection<ActivityDesignFacet> DesignFacets { get; init; } = [];

    /// <summary>Optional v1 elsa.activity-palette presentation hints; never runtime admission rules.</summary>
    public JsonElement? PaletteHints { get; init; }

    /// <summary>
    /// The runtime type a compiled node carries for this CLR activity when it declares <c>public const string ActivityType</c>
    /// (for example <c>Elsa.HttpEndpoint</c>, whose <see cref="ActivityTypeKey"/> is the CLR full name). Null when the activity
    /// declares none, so the node's stamped type equals <see cref="ActivityTypeKey"/>.
    /// </summary>
    public string? RuntimeActivityType { get; init; }

    /// <summary>
    /// Whether the activity type is marked <c>[AccessesUndeclaredVariables]</c> (spec 1231 FR-026, FR-036): it may read
    /// and write any visible variable by free name, so Studio shows it as possibly writing every visible variable.
    /// </summary>
    public bool AccessesUndeclaredVariables { get; init; }

    /// <summary>
    /// The type of this CLR activity's whole result (<c>$result</c>), as publication pins it from the activity's single
    /// <c>IActivityResult&lt;TResult&gt;</c> (for example <c>Object</c> for <c>Activity&lt;object?&gt;</c>). Null when the
    /// activity declares no such result or its CLR type is unknown here.
    /// </summary>
    public ActivityTypeReferenceView? Result { get; init; }
}

/// <summary>
/// Provenance of a persisted catalog entry: which reconciliation source produced the version
/// (<see cref="SourceKind"/>/<see cref="SourceId"/>, persisted on the version row) and — for CLR-provided
/// activities — which shell feature provides the activity type (<see cref="FeatureId"/>, resolved
/// best-effort; null when the consumer is not the CLR activity consumer or attribution is unresolvable).
/// The named feature may currently be disabled in the shell composition: the catalog is folder-scanned,
/// so the id is the "enable feature X to use this activity" signal. Built-in engine-intrinsic entries
/// carry no provenance.
/// </summary>
public sealed record ActivityAuthoringProvenanceView(
    string SourceKind,
    string SourceId,
    string? FeatureId);

/// <summary>
/// Present only on built-in engine-intrinsic catalog entries (e.g. Set Variable, Set Output). It tells
/// the authoring client that placing this descriptor must materialize an engine-owned intrinsic node —
/// an <c>ActivityNode</c> carrying an <c>AuthoredWorkflowIntrinsic</c> — rather than a catalog activity
/// reference. The intrinsic never activates a CLR activity at runtime: the engine writes the
/// variable or workflow output directly. <see cref="Kind"/> is the authored intrinsic kind
/// (e.g. <c>Set</c>, <c>SetOutput</c>); the input-key fields name which descriptor inputs the client maps
/// onto the intrinsic's variable target, value, and (for Set Output) literal output name.
/// </summary>
public sealed record ActivityAuthoringIntrinsicView(
    string Kind,
    string ValueInputKey,
    string? VariableInputKey,
    string? OutputNameInputKey);

/// <summary>
/// One input of an authoring descriptor. <see cref="IsSensitive"/> and <see cref="IsCredential"/> carry the
/// activity's sensitivity declaration and are always present: false for an input that declares nothing and for every
/// engine-intrinsic input. A credential input is sensitive too, and accepts only a secret reference or no binding.
/// <see cref="Tier"/> is the presentation-only disclosure group (<c>essential</c>, <c>optional</c>,
/// <c>setting</c>) and is <see langword="null"/> when the activity does not declare one or the stored
/// value is not one of those three strings. The client then applies its own default.
/// </summary>
public sealed record ActivityInputDescriptorView(
    string ReferenceKey,
    string Name,
    string Type,
    // The collection shape of the input's CLR type (Single/Array/List/HashSet/Dictionary). Together with
    // <see cref="Type"/> (the element-type alias) this lets the editor render a list/dictionary item editor
    // for a collection-typed input instead of a scalar text box (#924).
    CollectionKind CollectionKind,
    string? DisplayName,
    string? Description,
    float Order,
    string? Category,
    bool IsBrowsable,
    bool IsRequired,
    bool IsNullable,
    string? UiHint,
    JsonElement? DefaultValue,
    string? DefaultSyntax,
    JsonElement? UiSpecifications,
    bool IsSensitive,
    bool IsCredential,
    string? Tier = null,
    string? ConnectionType = null,
    string? VariableAccess = null);

public sealed record ActivityOutputDescriptorView(
    string Name,
    string Type,
    CollectionKind CollectionKind,
    string? DisplayName,
    string? Description,
    string? Category,
    bool IsBrowsable)
{
    /// <summary>The stable contract reference key, when the output declares one.</summary>
    public string? ReferenceKey { get; init; }
}

public sealed record ActivityPortDescriptorView(
    string Name,
    string? DisplayName,
    string? Type,
    bool IsBrowsable,
    string? ReferenceKey = null);

public sealed record ActivityAuthoringTemplateView(
    string NodeId,
    string ActivityVersionId,
    IReadOnlyDictionary<string, ActivityArgumentValue> Inputs,
    IReadOnlyDictionary<string, ActivityArgumentValue> Outputs,
    ActivityAuthoringStructureView? Structure);

public sealed record ActivityAuthoringStructureView(string Kind, string SchemaVersion, JsonElement Payload);
