namespace Elsa.Secrets.Management.Rotate;

/// <summary>Serializes rotations of the same secret across service scopes in this process.</summary>
internal sealed class SecretRotationGate
{
    private static readonly Lock _registryLock = new();
    private static readonly Dictionary<(string TenantId, string Name), SecretRotationGate> _gates = [];

    private readonly (string TenantId, string Name) _key;
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private int _users;

    private SecretRotationGate((string TenantId, string Name) key) => _key = key;

    public static async Task<SecretRotationGate> EnterAsync(string tenantId, string normalizedName, CancellationToken cancellationToken)
    {
        var key = (tenantId, normalizedName);
        SecretRotationGate? gate;
        lock (_registryLock)
        {
            if (!_gates.TryGetValue(key, out gate))
            {
                gate = new SecretRotationGate(key);
                _gates.Add(key, gate);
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
        lock (_registryLock)
        {
            if (--_users != 0)
                return;

            _gates.Remove(_key);
            _semaphore.Dispose();
        }
    }
}
