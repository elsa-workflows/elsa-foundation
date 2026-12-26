using System.Text;
using Contract = Elsa.Workflows.Engine.Contracts;
using Durable = Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Durable;

/// <summary>The opaque actor metadata budget, expressed in UTF-8 bytes before provider encoding.</summary>
internal static class HeaderLimits
{
    internal const int MaxTypeDataBytes = Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.TypeDataBytes;
    internal const int MaxLabels = 6;
    internal const int MaxLabelBytes = 1_024;
    internal const int VariableHeaderReserve = MaxTypeDataBytes + 2 * MaxLabels * MaxLabelBytes;

    internal static bool FitsStart(string type, string typeData, string? input) =>
        FitsType(type) && FitsTypeData(typeData) && Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.FitsContent(input, Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.StartContentBytes);

    internal static void ValidateStart(string type, string typeData, string? input)
    {
        RequireName(type, nameof(type));
        RequireContent(typeData, nameof(typeData), MaxTypeDataBytes);
        RequireContent(input, nameof(input), Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.StartContentBytes);
    }

    private static bool FitsType(string type) => Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.FitsName(type);

    private static bool FitsTypeData(string typeData) => Encoding.UTF8.GetByteCount(typeData) <= MaxTypeDataBytes;

    internal static void ValidateTypeData(string typeData)
    {
        if (!FitsTypeData(typeData))
            throw new ArgumentException("An actor may store at most 16 KiB of UTF-8 type data.", nameof(typeData));
    }

    internal static void RequireName(string value, string parameter, bool preservesCodeUnits = false)
    {
        if (!Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.FitsName(value, preservesCodeUnits))
            throw new Contract.MetadataLimitExceeded(parameter, Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.NameBytes);
    }

    internal static void RequireKind(string value, string parameter)
    {
        if (!Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.FitsKind(value))
            throw new Contract.MetadataLimitExceeded(parameter, Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.KindBytes);
    }

    internal static void RequireContent(string? value, string parameter, int limit = Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.MessageContentBytes)
    {
        if (!Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.FitsContent(value, limit))
            throw new Contract.MetadataLimitExceeded(parameter, limit);
    }
}
