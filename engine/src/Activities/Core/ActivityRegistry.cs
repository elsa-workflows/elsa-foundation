using Elsa.Primitives.Versioning;

namespace Elsa.Activities;

/// <summary>Resolves declared activity keys and compatible versions for a composed host.</summary>
public sealed class ActivityRegistry : IActivityRegistry
{
    /// <summary>The consumer for durable catalog rows supplied by a registry source.</summary>
    public const string CatalogConsumer = "elsa.activity-registry";

    private readonly Snapshot _activities;

    public ActivityRegistry(IEnumerable<ActivityRegistration> registrations, IEnumerable<IActivitySource>? sources = null)
        => _activities = new(registrations.Concat((sources ?? []).SelectMany(Read)));

    public IReadOnlyList<ActivityRegistration> All => _activities.Registrations;

    /// <inheritdoc />
    public ActivityRegistration? Find(string type, string version) =>
        SemVer.TryParse(version, out var pin) ? _activities.Find(type, pin.Major) : null;

    private static IEnumerable<ActivityRegistration> Read(IActivitySource source)
    {
        foreach (var registration in source.Activities())
        {
            registration.ProvidedBy ??= source.GetType();
            yield return registration;
        }
    }

    private static bool IsDeclaredKey(string key)
    {
        var names = key.Split('.');
        return names.Length is 2 or 3 && names.All(name => name.Length > 0 && char.IsAsciiLetterUpper(name[0]) && name.All(char.IsAsciiLetterOrDigit));
    }

    private sealed class Snapshot
    {
        private const string HowToDeclareKey = "Give one of the classes its own key with [Activity(\"Owner.Name\")].";

        private readonly Dictionary<(string Type, int Major), (SemVer Version, ActivityRegistration Registration)> _latest = new();

        public Snapshot(IEnumerable<ActivityRegistration> registrations)
        {
            var all = new List<ActivityRegistration>();
            var versions = new HashSet<(string Type, SemVer Version)>();
            var known = new Dictionary<string, ActivityRegistration>(StringComparer.Ordinal);
            foreach (var registration in registrations)
            {
                var descriptor = registration.Descriptor;
                if (!IsDeclaredKey(descriptor.Type))
                    throw new ArgumentException($"Activity key '{descriptor.Type}' must be an owner and a name in Pascal case, such as Owner.Name, with at most one group between them, such as Owner.Group.Name.", nameof(registrations));
                if (!SemVer.TryParse(descriptor.Version, out var version))
                    throw new ArgumentException($"Activity '{descriptor.Type}' has an invalid semantic version '{descriptor.Version}'.", nameof(registrations));
                if (!versions.Add((descriptor.Type, version)))
                    throw new ArgumentException($"Activity '{descriptor.Type}' version '{descriptor.Version}' is registered more than once. {HowToDeclareKey}", nameof(registrations));
                // Classes that declare the same key are versions of one activity. Two that only have the same name are not.
                if (known.TryGetValue(descriptor.Type, out var other) && other.ImplementationType != registration.ImplementationType &&
                    (IsNamedAfterItsClass(other) || IsNamedAfterItsClass(registration)))
                    throw new ArgumentException($"Two activities have the key '{descriptor.Type}', and it is the name of a class that declares none. {HowToDeclareKey}", nameof(registrations));

                known[descriptor.Type] = registration;
                all.Add(registration);
                var key = (descriptor.Type, version.Major);
                if (!_latest.TryGetValue(key, out var latest) || version > latest.Version)
                    _latest[key] = (version, registration);
            }

            Registrations = all.AsReadOnly();
        }

        public IReadOnlyList<ActivityRegistration> Registrations { get; }

        private static bool IsNamedAfterItsClass(ActivityRegistration registration) => registration.ImplementationType is { } activity &&
            !activity.IsDefined(typeof(ActivityAttribute), inherit: false) && ActivityAttribute.KeyOf(activity) == registration.Descriptor.Type;

        public ActivityRegistration? Find(string type, int major) => _latest.GetValueOrDefault((type, major)).Registration;
    }
}
