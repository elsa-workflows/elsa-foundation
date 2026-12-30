using System.Text;
using Contract = Elsa.Actors.Core;
using Durable = Elsa.Actors.Durable;

namespace Elsa.Actors.Durable;

/// <summary>The opaque actor metadata budget, expressed in UTF-8 bytes before provider encoding.</summary>
internal static class HeaderLimits
{
    internal const int MaxTypeDataBytes = Elsa.Actors.Durable.FoundationMetadataLimits.TypeDataBytes;
    internal const int MaxLabels = 6;
    internal const int MaxLabelBytes = 1_024;
    internal const int VariableHeaderReserve = MaxTypeDataBytes + 2 * MaxLabels * MaxLabelBytes;

    internal static bool FitsStart(string type, string typeData, string? input) =>
        FitsType(type) && FitsTypeData(typeData) && Elsa.Actors.Durable.FoundationMetadataLimits.FitsContent(input, Elsa.Actors.Durable.FoundationMetadataLimits.StartContentBytes);

    internal static void ValidateStart(string type, string typeData, string? input)
    {
        RequireName(type, nameof(type));
        RequireContent(typeData, nameof(typeData), MaxTypeDataBytes);
        RequireContent(input, nameof(input), Elsa.Actors.Durable.FoundationMetadataLimits.StartContentBytes);
    }

    private static bool FitsType(string type) => Elsa.Actors.Durable.FoundationMetadataLimits.FitsName(type);

    private static bool FitsTypeData(string typeData) => Encoding.UTF8.GetByteCount(typeData) <= MaxTypeDataBytes;

    internal static void ValidateTypeData(string typeData)
    {
        if (!FitsTypeData(typeData))
            throw new ArgumentException("An actor may store at most 16 KiB of UTF-8 type data.", nameof(typeData));
    }

    internal static void RequireName(string value, string parameter, bool preservesCodeUnits = false)
    {
        if (!Elsa.Actors.Durable.FoundationMetadataLimits.FitsName(value, preservesCodeUnits))
            throw new Contract.MetadataLimitExceeded(parameter, Elsa.Actors.Durable.FoundationMetadataLimits.NameBytes);
    }

    internal static void RequireKind(string value, string parameter)
    {
        if (!Elsa.Actors.Durable.FoundationMetadataLimits.FitsKind(value))
            throw new Contract.MetadataLimitExceeded(parameter, Elsa.Actors.Durable.FoundationMetadataLimits.KindBytes);
    }

    internal static void RequireContent(string? value, string parameter, int limit = Elsa.Actors.Durable.FoundationMetadataLimits.MessageContentBytes)
    {
        if (!Elsa.Actors.Durable.FoundationMetadataLimits.FitsContent(value, limit))
            throw new Contract.MetadataLimitExceeded(parameter, limit);
    }
}
