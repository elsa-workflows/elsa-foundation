using System.Text.Json;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

internal sealed class FixedAccessor(string scope) : IPersistenceAccessContextAccessor
{
    public PersistenceAccessContext Current { get; } = PersistenceAccessContext.Scoped(new PersistenceScope(scope));
}

internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

internal sealed class AdmissionAccess : IPersistenceAccessContextAccessor
{
    public PersistenceAccessContext Current { get; } = PersistenceAccessContext.Scoped(new("default"));
}

internal sealed class AdmissionCodec : IRuntimeRecoveryContinuationCodec
{
    public string Encode(string purpose, ReadOnlySpan<byte> payload) => purpose + ":" + Convert.ToBase64String(payload);

    public byte[] Decode(string purpose, string token) => Convert.FromBase64String(token[(purpose.Length + 1)..]);

    public string EncodeJson(string purpose, ReadOnlySpan<byte> payload) => Encode(purpose, payload);

    public byte[] DecodeJson(string purpose, string token) => Decode(purpose, token);
}
