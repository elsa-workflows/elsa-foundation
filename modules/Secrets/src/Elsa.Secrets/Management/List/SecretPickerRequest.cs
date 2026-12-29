namespace Elsa.Secrets.Management.List;

internal sealed class SecretPickerRequest
{
    public string? Search { get; set; }
    public IReadOnlyList<string> TypeNames { get; set; } = [];
    public IReadOnlyList<string> StoreNames { get; set; } = [];
    public string? Scope { get; set; }
    public bool ActiveOnly { get; set; } = true;
}
