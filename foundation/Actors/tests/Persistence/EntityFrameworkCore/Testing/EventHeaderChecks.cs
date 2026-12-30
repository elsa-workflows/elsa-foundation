using Elsa.Actors.Admissions;
using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

public static class EventHeaderChecks
{
    public static void CheckDirectNullHeaders(ActorDb db)
    {
        var prefixes = new[]
        {
            RootAdmissionWire.DirectPrefix, RootAdmissionWire.AuthoredEventDirectPrefix, RootAdmissionWire.PublicEventDirectPrefix,
            RootAdmissionWire.HeldDirectPrefix, RootAdmissionWire.HeldPublicEventDirectPrefix
        };
        var reference = new string('A', 64);
        foreach (var prefix in prefixes)
        {
            var row = new MessageEntity
            {
                Start = prefix + "null",
                ReplyTo = prefix == RootAdmissionWire.HeldDirectPrefix || prefix == RootAdmissionWire.HeldPublicEventDirectPrefix
                    ? ReplyTo.Of("owner", "request", 100) : null
            };
            try
            {
                _ = DirectRows.Decode(db, row, reference);
                throw new InvalidOperationException("A null stored direct header was accepted.");
            }
            catch (StoreException error) when (error.Failure == Failure.Definite &&
                error.Message.Contains("differs from its admitted identity", StringComparison.Ordinal))
            {
            }
        }
    }
}
