using Elsa.Actors.Admissions;
using Elsa.Actors.Simulation;

namespace Elsa.Actors.Persistence.Conformance;

public static class AdmissionFixtures
{
    public static int HeldCallerLimit => OperatorAdmission.HeldCallerLimit;
    public static HeldRootRequest Open(RequestLog log, string tenant, string node, string id, long deadline) =>
        new(tenant, node, log.Requests.OpenBound(id, deadline, tenant, ambient: null), ReleaseBeforeCommit: false, KeepFor: null);
    public static int EventRecipientCount(HeldRootRequest request) => request.Caller.EventRecipientCount;
    public static string SealRunning(FoundationReadCursor cursor, string tenant, string reference) =>
        RootSelection.SealRunning(cursor, tenant, reference);
    public static string SealTerminal(FoundationReadCursor cursor, string tenant, string reference, long revision, long at) =>
        RootSelection.SealTerminal(cursor, tenant, reference, revision, at);
    public static string SealPark(FoundationReadCursor cursor, string tenant, string reference, long revision, long at) =>
        RootSelection.SealPark(cursor, tenant, reference, revision, at);
}
