
namespace Elsa.Connections.Core.Types;

public interface IConnectionTypeRegistry
{
    IConnectionTypeProvider? Find(string name);

    IReadOnlyList<IConnectionTypeProvider> List();
}
