namespace Elsa.Connections.Core;

public static class ConnectionFaultCodes
{
    public const string Unavailable = "ConnectionUnavailable";
    public const string HostNotAllowed = "ConnectionHostNotAllowed";
    public const string OwnerNotSupported = "ConnectionOwnerNotSupported";
    public const string InsecureHttp = "ConnectionInsecureHttp";
    public const string Forbidden = "ConnectionForbidden";
    public const string IdentityChanged = "ConnectionIdentityChanged";
    public const string RevisionChanged = "ConnectionRevisionChanged";

    /// <summary>
    /// Spec 1260: the run's tenant is not admitted to the host's connections. The connection itself is fine; this is not
    /// <see cref="Unavailable"/>.
    /// </summary>
    public const string NotAdmitted = Elsa.Workflows.Runtime.Core.Models.WorkflowConnectionAdmission.NotAdmittedCode;
}
