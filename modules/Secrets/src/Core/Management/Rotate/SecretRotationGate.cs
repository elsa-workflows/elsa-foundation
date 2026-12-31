namespace Elsa.Secrets.Core.Management.Rotate;

/// <summary>Serializes rotations of the same secret across service scopes in this process.</summary>
internal sealed class SecretRotationGate
{
    private static readonly Lock RegistryLock = new();
    private static readonly Dictionary<(string TenantId, string Name), SecretRotationGate> Gates = [];

    private readonly (string TenantId, string Name) _key;
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private int _users;

    private SecretRotationGate((string TenantId, string Name) key) => _key = key;

    public static async Task<SecretRotationGate> EnterAsync(string tenantId, string normalizedName, CancellationToken cancellationToken)
    {
        var key = (tenantId, normalizedName);
        SecretRotationGate? gate;
        lock (RegistryLock)
        {
            if (!Gates.TryGetValue(key, out gate))
            {
                gate = new SecretRotationGate(key);
                Gates.Add(key, gate);
            }

            // Count waiters before releasing the registry lock so a handoff cannot create a second gate.
            gate._users++;
        }

        try
        {
            await gate._semaphore.WaitAsync(cancellationToken);
            return gate;
        }
        catch
        {
            gate.RemoveUser();
            throw;
        }
    }

    public void Exit()
    {
        _semaphore.Release();
        RemoveUser();
    }

    private void RemoveUser()
    {
        lock (RegistryLock)
        {
            if (--_users != 0)
                return;

            Gates.Remove(_key);
            _semaphore.Dispose();
        }
    }
}
