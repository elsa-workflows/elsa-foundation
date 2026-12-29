using System.Text.Json;
using Elsa.Activities.Http.Receiving;
using Elsa.Decisions.Core;
using Elsa.Expressions.Core.Contracts;
using Elsa.Primitives.Models;
using Microsoft.Extensions.Logging;

namespace Elsa.Persistence.EntityFrameworkCore.Migrations.Tests.StoredData;

/// <summary>
/// The types a workflow can give its variables, inputs and outputs, by the alias that a stored workflow names them with. A
/// run keeps such a value as JSON in the form recorded here.
/// </summary>
internal static class StoredValues
{
    private static readonly JsonSerializerOptions Options = StoredDocument.StaticMember<JsonSerializerOptions>("ActivityValues.Options");

    /// <summary>The types that activities have for inputs and outputs, but a variable can't have.</summary>
    private static readonly Type[] OtherTypes = [typeof(DecisionValue), typeof(ResponseMode), typeof(LogLevel)];

    public static IEnumerable<(string Alias, IReadOnlyList<string> Lines)> All() => StoredDocument.InstancesOf<IVariableTypeDescriptorProvider>()
        .SelectMany(provider => provider.GetDescriptors())
        .Select(descriptor => (descriptor.Alias, descriptor.ClrType))
        .Concat(OtherTypes.Select(type => (Alias: TypeAliasConvention.CanonicalAlias(type), ClrType: type)))
        .OrderBy(type => type.Alias, StringComparer.Ordinal)
        .Select(type => (type.Alias, JsonShape.Lines(type.ClrType, Options)));
}
