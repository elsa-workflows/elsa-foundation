using Elsa.Secrets.Core;
namespace Elsa.Secrets.Management.List;

public sealed class SecretQuery
{
    public string? Search { get; set; }
    public string? TypeName { get; set; }
    public ICollection<string> TypeNames { get; set; } = [];
    public string? StoreName { get; set; }
    public ICollection<string> StoreNames { get; set; } = [];
    public string? Scope { get; set; }
    public SecretStatus? Status { get; set; }
    public bool ActiveOnly { get; set; }
    public int? Page { get; set; }
    public int? PageSize { get; set; }
}
