namespace Elsa.Secrets.Core.Management;

public sealed class SecretPickerRequest
{
    public string? Search { get; set; }
    public ICollection<string> TypeNames { get; set; } = [];
    public ICollection<string> StoreNames { get; set; } = [];
    public string? Scope { get; set; }
    public bool ActiveOnly { get; set; } = true;
}
