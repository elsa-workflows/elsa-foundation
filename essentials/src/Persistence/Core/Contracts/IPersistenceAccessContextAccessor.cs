using Elsa.Persistence.Core.Models;

namespace Elsa.Persistence.Core.Contracts;

/// <summary>Supplies the immutable persistence access selected for the current dependency-injection scope.</summary>
public interface IPersistenceAccessContextAccessor
{
    PersistenceAccessContext Current { get; }
}
