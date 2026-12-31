namespace Elsa.Connections.OAuth;

/// <summary>Authorization cannot begin until someone changes the connection or the host's configuration, as the message says.</summary>
internal sealed class OAuthAuthorizationException(string message, Exception? innerException = null) : Exception(message, innerException);
