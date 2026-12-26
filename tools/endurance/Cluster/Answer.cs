namespace Elsa.Endurance.Cluster;

/// <summary>What a caller knows after it asked the cluster for something.</summary>
internal enum Answer
{
    /// <summary>The cluster said yes, so the work must be done.</summary>
    Accepted,

    /// <summary>The cluster said no, so nothing may happen.</summary>
    Refused,

    /// <summary>No clear answer, for example because the host died. The work may be done completely or not at all.</summary>
    Unknown
}
