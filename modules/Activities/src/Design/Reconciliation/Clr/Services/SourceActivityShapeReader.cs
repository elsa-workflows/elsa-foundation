using System.Collections.Immutable;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Services;
using Elsa.Primitives.Extensions;
using Elsa.Primitives.Models;

namespace Elsa.Activities.Design.Reconciliation.Clr.Services;

/// <summary>Reads the result shape of an activity without a class. The outputs in its descriptor are all that says what the result holds.</summary>
internal sealed class SourceActivityShapeReader(ActivityDescriptor activity, string revision, ActivitySerializedShapeLimits limits,
    CancellationToken cancellationToken)
{
    /// <summary>The outputs that are a part of the result, each with the members that lead to it.</summary>
    private readonly (string[] Path, ActivityOutputDescriptor Output)[] _parts =
        [.. activity.Outputs.Where(output => output.Path is not (null or "" or "$")).Select(output => (output.Path!.Split('.'), output))];

    private int _remainingMembers = limits.MaximumMembers;

    public ActivitySerializedShape ReadResult(ActivityResultDescriptor result, ImmutableArray<string> path)
    {
        var type = Reference(result.Type, result.CollectionKind, result.Element);
        return _parts.Length == 0
            ? ReadValue(type, path, isNullable: false, ActivitySerializedPresence.Required, representation: null, limits.MaximumDepth)
            : ReadPart(path, limits.MaximumDepth) is var shape && path.IsEmpty ? shape with { Type = type } : shape;
    }

    public ActivitySerializedShape ReadOutput(ActivityOutputDescriptor output, ImmutableArray<string> path) => ReadOutput(output, path, limits.MaximumDepth);

    private ActivitySerializedShape ReadPart(ImmutableArray<string> path, int depth)
    {
        if (_parts.FirstOrDefault(part => path.AsSpan().StartsWith(part.Path)) is { Output: { } output } match)
            return ReadOutput(output, path[match.Path.Length..], depth);

        var below = _parts.Where(part => part.Path.AsSpan().StartsWith(path.AsSpan())).ToArray();
        if (below.Length == 0)
            return new(ActivitySerializedShapeState.Unknown, ActivitySerializedValueKind.Unknown, null, revision, ActivityValueJsonProfile.Revision, revision)
            {
                ReasonCode = "activity.shape.member-not-declared"
            };

        var members = ImmutableArray.CreateBuilder<ActivitySerializedMember>();
        var reason = depth == 0 ? "activity.shape.depth-limit" : null;
        foreach (var name in depth == 0 ? [] : below.Select(part => part.Path[path.Length]).Distinct(StringComparer.Ordinal))
        {
            if (_remainingMembers == 0)
            {
                reason = "activity.shape.member-limit";
                break;
            }
            _remainingMembers--;
            var member = ReadPart(path.Add(name), depth - 1);
            if (member.State == ActivitySerializedShapeState.Truncated)
                reason ??= member.ReasonCode;
            members.Add(new(name, DisplayName(path.Add(name)), member));
        }
        return new(reason is null ? ActivitySerializedShapeState.Known : ActivitySerializedShapeState.Truncated, ActivitySerializedValueKind.Object,
            new(TypeAliasConvention.AnyAlias), revision, ActivityValueJsonProfile.Revision, revision)
        {
            IsNullable = false,
            Presence = path.IsEmpty || below.Any(part => part.Output.IsRequired) ? ActivitySerializedPresence.Required : ActivitySerializedPresence.Optional,
            Members = members.ToImmutable(),
            ReasonCode = reason
        };
    }

    private string DisplayName(ImmutableArray<string> path) =>
        _parts.FirstOrDefault(part => part.Path.AsSpan().SequenceEqual(path.AsSpan())).Output?.DisplayName ?? path[^1].Humanize();

    private ActivitySerializedShape ReadOutput(ActivityOutputDescriptor output, ImmutableArray<string> path, int depth) =>
        ReadValue(Reference(output.Type, output.CollectionKind, output.Element), path, output.IsNullable,
            output.IsRequired ? ActivitySerializedPresence.Required : ActivitySerializedPresence.Optional, output.SourceRepresentation, depth);

    // A source has no .NET type of its own to describe, so a type that isn't built in reads as any JSON.
    private ActivitySerializedShape ReadValue(TypeReference type, ImmutableArray<string> path, bool isNullable, ActivitySerializedPresence presence,
        ValueRepresentation? representation, int depth)
    {
        var shape = new ClrSerializedShapeReader(revision, new(depth, _remainingMembers), cancellationToken).Read(
            TypeReferenceFactory.Close(TypeAliasConvention.FindBuiltInType(type.Alias) ?? typeof(object), type), type, path, isNullable, presence, representation);
        _remainingMembers -= CountMembers(shape);
        return shape;
    }

    private static int CountMembers(ActivitySerializedShape? shape) => shape is null ? 0
        : shape.Members.Sum(member => 1 + CountMembers(member.Shape)) + CountMembers(shape.Element) + CountMembers(shape.MapValue);

    private static TypeReference Reference(string alias, string? kind, TypeReference? element) =>
        new(alias, kind is null ? CollectionKind.Single : Enum.Parse<CollectionKind>(kind, ignoreCase: true), element);
}
