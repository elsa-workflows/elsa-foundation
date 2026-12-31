namespace Elsa.Secrets.Core.Management.List;

/// <summary>Filters and zero-based paging for visible secret metadata.</summary>
public sealed record SecretQuery(
    string? Search = null,
    string? TypeName = null,
    IReadOnlyList<string>? TypeNames = null,
    string? StoreName = null,
    IReadOnlyList<string>? StoreNames = null,
    string? Scope = null,
    SecretStatus? Status = null,
    bool ActiveOnly = false,
    int? Page = null,
    int? PageSize = null)
{
    public override string ToString() => nameof(SecretQuery);
}
