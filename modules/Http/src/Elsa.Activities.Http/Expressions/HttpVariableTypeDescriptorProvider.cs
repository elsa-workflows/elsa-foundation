using Elsa.Activities.Http.Receiving;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;

namespace Elsa.Activities.Http.Expressions;

/// <summary>Registers <see cref="HttpRequestModel"/> as a selectable variable type when HTTP activities are enabled.</summary>
internal sealed class HttpVariableTypeDescriptorProvider : IVariableTypeDescriptorProvider
{
    private static readonly IReadOnlySet<CollectionKind> CollectionKinds = new HashSet<CollectionKind> { CollectionKind.Single };

    public IEnumerable<TypeDescriptor> GetDescriptors()
    {
        yield return new TypeDescriptor(
            TypeAliasConvention.CanonicalAlias(typeof(HttpRequestModel)),
            typeof(HttpRequestModel),
            "HTTP Request",
            "HTTP",
            "none",
            CollectionKinds,
            SupportsDurability: true);
    }
}
