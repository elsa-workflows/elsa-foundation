namespace Elsa.Workflows.Design.Validations.Core.SuspectedSecrets;

/// <summary>
/// Why a value is suspected to hold a secret. The report of the Elsa 3 migration tool writes these values
/// (<c>suspectedSecrets.findings[].kind</c>).
/// </summary>
public static class SuspectedSecretKinds
{
    /// <summary>A fixed value whose name says that it is a credential: a field, header, variable, or a member of a body or script.</summary>
    public const string NamedValue = "named-value";

    /// <summary>A URL with a user name and password in it.</summary>
    public const string UrlLogin = "url-login";

    /// <summary>A fixed <c>Bearer</c> or <c>Basic</c> authorization value.</summary>
    public const string AuthorizationValue = "authorization-value";

    /// <summary>A private key in PEM form.</summary>
    public const string PrivateKey = "private-key";

    /// <summary>A value in the format of a well-known token, such as a JSON Web Token or a cloud provider's access key.</summary>
    public const string KnownFormat = "known-format";
}
