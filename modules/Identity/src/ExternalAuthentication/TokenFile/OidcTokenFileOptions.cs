namespace Elsa.Foundation.Identity.ExternalAuthentication.Oidc.TokenFile;

public sealed class OidcTokenFileOptions
{
    /// <summary>The only authorities that may receive the token, exactly as in the settings of the connection.</summary>
    public List<string> Authorities { get; set; } = [];
    /// <summary>The file that the platform keeps up to date. AKS names it in <c>AZURE_FEDERATED_TOKEN_FILE</c>, which is the default.</summary>
    public string? TokenFile { get; set; } = Environment.GetEnvironmentVariable("AZURE_FEDERATED_TOKEN_FILE");
}
