using Elsa.Secrets.Core;

namespace Elsa.Secrets.Management.List;

internal sealed record SecretQuery(
    string? Search = null,
    string? TypeName = null,
    IReadOnlyList<string>? TypeNames = null,
    string? StoreName = null,
    IReadOnlyList<string>? StoreNames = null,
    string? Scope = null,
    SecretStatus? Status = null,
    bool ActiveOnly = false,
    int? Page = null,
    int? PageSize = null);
