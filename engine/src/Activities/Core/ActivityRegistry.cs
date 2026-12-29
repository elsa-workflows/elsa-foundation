using Elsa.Primitives.Versioning;

namespace Elsa.Activities;

/// <summary>Resolves declared activity keys and compatible versions for a composed host.</summary>
public sealed class ActivityRegistry : IActivityRegistry
{
    /// <summary>The consumer for durable catalog rows supplied by a registry source.</summary>
    public const string CatalogConsumer = "elsa.activity-registry";

    private readonly Snapshot _registered;
    private readonly IActivitySource[] _sources;

    public ActivityRegistry(IEnumerable<ActivityRegistration> registrations, IEnumerable<IActivitySource>? sources = null)
    {
        _registered = new Snapshot(registrations);
        _sources = sources?.ToArray() ?? [];
    }

    public IReadOnlyList<ActivityRegistration> All => ReadSnapshot().Registrations;

    /// <inheritdoc />
    public ActivityRegistration? Find(string type, string version) =>
        SemVer.TryParse(version, out var pin) ? ReadSnapshot().Find(type, pin.Major) : null;

    private Snapshot ReadSnapshot() => _sources.Length == 0
        ? _registered
        : new Snapshot(_registered.Registrations.Concat(_sources.SelectMany(source => source.Activities())));

    private static bool IsDeclaredKey(string key)
    {
        var dot = key.IndexOf('.');
        return dot >= 1 && IsName(key.AsSpan(0, dot)) && IsName(key.AsSpan(dot + 1));

        static bool IsName(ReadOnlySpan<char> name)
        {
            if (name.IsEmpty || !char.IsAsciiLetterUpper(name[0]))
                return false;

            foreach (var character in name[1..])
                if (!char.IsAsciiLetterOrDigit(character))
                    return false;

            return true;
        }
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
                    throw new ArgumentException($"Activity key '{descriptor.Type}' must have an owner and a name in Pascal case. Declare one with [Activity(\"Owner.Name\")].", nameof(registrations));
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
