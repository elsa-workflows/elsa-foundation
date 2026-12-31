namespace Elsa.Connections.Core.OAuth;

/// <summary>
/// The managed secret field that holds the tokens a connection was granted. Deleting the connection deletes it, and no
/// connection can bind it as a credential, because that would skip the limits on where the tokens may go.
/// </summary>
public static class OAuthGrantFields
{
    public const string Grant = "oauth2-grant";
}
