using Elsa.Expressions.Core.Contracts;

namespace Elsa.Connections.Expressions;

internal sealed class ConnectionExpressionDescriptorProvider : IExpressionDescriptorProvider
{
    public IEnumerable<IExpressionDescriptor> GetDescriptors()
    {
        yield return new ConnectionExpressionDescriptor();
    }
}
