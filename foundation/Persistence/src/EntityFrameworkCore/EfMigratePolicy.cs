namespace Elsa.Persistence.EntityFrameworkCore;

/// <summary>
/// Dual apply modes: in-process auto-migrate after feature enablement, and fail-closed validate so CI/CD
/// can start with auto-migrate off.
/// </summary>
public enum EfMigratePolicy
{
    AutoMigrate = 0,
    Validate = 1
}
