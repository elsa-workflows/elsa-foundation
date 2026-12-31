using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using Elsa.Activities;
using Elsa.Activities.Design.Core.Reconciliation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Elsa.Workflows.Design.CodeGeneration;

/// <summary>
/// Generates deterministic, authoring-only activity-call facades from compile-time activity metadata.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ActivityCallGenerator : IIncrementalGenerator
{
    public const string GeneratedHintName = "ElsaActivityCalls.g.cs";
    public const string DuplicateFacadeDiagnosticId = "VFAUTHGEN001";
    public const string UnsupportedShapeDiagnosticId = "VFAUTHGEN002";
    private const string UnmarkedSecretDiagnosticId = "VFAUTHGEN003";

    private const string RegisteredNamespace = "Elsa.Activities";
    private const string JsonNamespace = "System.Text.Json.Serialization";
    private const string InformationalVersionAttributeName = "System.Reflection.AssemblyInformationalVersionAttribute";

    private static readonly DiagnosticDescriptor DuplicateFacade = new(
        DuplicateFacadeDiagnosticId,
        "Duplicate activity-call method",
        "Activity-call method '{0}' is declared by both '{1}' and '{2}'. Method names must be unique.",
        "Elsa.Authoring",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnsupportedShape = new(
        UnsupportedShapeDiagnosticId,
        "Unsupported activity-call metadata",
        "Activity '{0}' has unsupported activity-call metadata: {1}",
        "Elsa.Authoring",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnmarkedSecret = new(
        UnmarkedSecretDiagnosticId,
        "Activity input looks like a secret",
        "Input '{0}' looks like a secret, but its value can be recorded. Mark it with [ActivityInput(IsCredential = true)] or [ActivityInput(IsSensitive = true)], or with IsSensitive = false when it holds no secret.",
        "Elsa.Authoring",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static readonly string[] SecretNames = { "Password", "Passphrase", "Secret", "ApiKey", "AccessKey", "PrivateKey", "Token", "ConnectionString" };

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var activities = context.CompilationProvider.Select(
            static (compilation, cancellationToken) => ReadActivities(compilation, cancellationToken));
        // A connector package has activities and no workflow builder. It gets the warning about secrets, but no methods and no errors about them.
        var hasWorkflowBuilder = context.CompilationProvider.Select(
            static (compilation, _) => !compilation.GetTypesByMetadataName("Elsa.Workflows.ISequenceBuilder").IsEmpty);
        context.RegisterSourceOutput(activities, static (output, candidates) => WarnAboutSecrets(output, candidates));
        context.RegisterSourceOutput(activities.Combine(hasWorkflowBuilder), static (output, source) =>
        {
            if (source.Right)
                Emit(output, source.Left);
        });
    }

    private static ImmutableArray<ActivityMetadata> ReadActivities(
        Compilation compilation,
        System.Threading.CancellationToken cancellationToken)
    {
        var activities = ImmutableArray.CreateBuilder<ActivityMetadata>();
        // Do not resolve the contract through Compilation.GetTypeByMetadataName. A consumer can
        // reference more than one assembly that carries the same contract metadata (for example,
        // an authoring stub package alongside the runtime contract assembly), in which case Roslyn
        // returns null for the ambiguous metadata name even though the activity symbols are valid.
        CollectActivities(compilation.Assembly.GlobalNamespace, activities, cancellationToken);
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CollectActivities(assembly.GlobalNamespace, activities, cancellationToken);
        }

        return activities.ToImmutable();
    }

    private static void CollectActivities(
        INamespaceSymbol namespaceSymbol,
        ImmutableArray<ActivityMetadata>.Builder activities,
        System.Threading.CancellationToken cancellationToken)
    {
        foreach (var memberNamespace in namespaceSymbol.GetNamespaceMembers())
        {
            cancellationToken.ThrowIfCancellationRequested();
            CollectActivities(memberNamespace, activities, cancellationToken);
        }

        foreach (var type in namespaceSymbol.GetTypeMembers())
        {
            cancellationToken.ThrowIfCancellationRequested();
            CollectActivity(type, activities, cancellationToken);
        }
    }

    private static void CollectActivity(
        INamedTypeSymbol type,
        ImmutableArray<ActivityMetadata>.Builder activities,
        System.Threading.CancellationToken cancellationToken)
    {
        if (type is { TypeKind: TypeKind.Class, IsAbstract: false, DeclaredAccessibility: Accessibility.Public, ContainingType: null } &&
            !HasChildren(type) &&
            ReadActivity(type) is { } activity)
            activities.Add(activity);

        foreach (var nestedType in type.GetTypeMembers())
        {
            cancellationToken.ThrowIfCancellationRequested();
            CollectActivity(nestedType, activities, cancellationToken);
        }
    }

    /// <summary>An activity that runs other activities, such as If, has a hand-written method, because the attributes cannot say how its children are written.</summary>
    private static bool HasChildren(INamedTypeSymbol type) =>
        FindTypeAttribute(type, RegisteredNamespace + ".ActivityChildSlotAttribute") is not null;

    private static ActivityMetadata? ReadActivity(INamedTypeSymbol type)
    {
        var declaration = FindTypeAttribute(type, RegisteredNamespace + ".ActivityAttribute");
        // A generic class that declares no key is a base for activities. One that declares a key is refused later.
        if (declaration is null && type.IsGenericType ||
            declaration?.NamedArguments.Any(argument => argument.Key == "IsDiscoverable" && argument.Value.Value is false) is true ||
            ResultType(type) is not { } resultType)
            return null;

        return ReadActivity(type, resultType, declaration is null
            ? ActivityKeyConvention.KeyOf(type.ContainingAssembly.Name, type.Name)
            : ReadString(declaration.ConstructorArguments, 0));
    }

    private static ITypeSymbol? ResultType(INamedTypeSymbol type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (current.ContainingNamespace.ToDisplayString() != RegisteredNamespace ||
                current.ContainingAssembly.Name != "Elsa.Activities.Core")
                continue;
            if (current.MetadataName is "Activity`1" or "StatefulActivity`3" or "CompositeActivity`1")
                return current.TypeArguments[0];
            // A composite without a declared result returns no value.
            if (current.MetadataName == "CompositeActivity")
                return current.ContainingAssembly.GetTypeByMetadataName(RegisteredNamespace + ".ActivityUnit");
        }

        return null;
    }

    private static ActivityMetadata ReadActivity(INamedTypeSymbol activityType, ITypeSymbol resultType, string key)
    {
        var inputs = EnumeratePublicProperties(activityType)
            .Where(property => !IsIgnored(property))
            .Select(property => new { Property = property, Attribute = FindPropertyAttribute(property, RegisteredNamespace + ".ActivityInputAttribute") })
            .Where(candidate => candidate.Attribute is not null || candidate.Property.SetMethod is { DeclaredAccessibility: Accessibility.Public })
            .Select(candidate => ReadInput(candidate.Property, candidate.Attribute))
            .ToImmutableArray();
        var outputs = resultType is INamedTypeSymbol namedResult ? ReadOutputs(namedResult) : ImmutableArray<OutputMetadata>.Empty;
        var location = activityType.Locations.FirstOrDefault(candidate => candidate.IsInSource) ?? Location.None;

        return new ActivityMetadata(
            activityType,
            activityType.Name,
            ResolveActivityVersionId(key, ResolveActivityVersion(activityType)),
            resultType,
            inputs,
            outputs,
            location);
    }

    private static AttributeData? FindTypeAttribute(INamedTypeSymbol type, string metadataName) =>
        type.GetAttributes().FirstOrDefault(candidate => IsAttribute(candidate, metadataName));

    private static IEnumerable<IPropertySymbol> EnumeratePublicProperties(INamedTypeSymbol type)
    {
        var properties = new Dictionary<string, IPropertySymbol>(StringComparer.Ordinal);
        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var property in current.GetMembers().OfType<IPropertySymbol>())
            {
                if (!property.IsStatic && !property.IsIndexer && property.DeclaredAccessibility == Accessibility.Public)
                {
                    if (!properties.ContainsKey(property.Name))
                        properties.Add(property.Name, property);
                }
            }
        }

        return properties.Values;
    }

    private static AttributeData? FindPropertyAttribute(IPropertySymbol property, string metadataName)
    {
        for (var current = property; current is not null; current = current.OverriddenProperty)
            if (current.GetAttributes().FirstOrDefault(candidate => IsAttribute(candidate, metadataName)) is { } attribute)
                return attribute;

        return null;
    }

    private static bool IsIgnored(IPropertySymbol property) =>
        FindPropertyAttribute(property, RegisteredNamespace + ".ActivityIgnoreAttribute") is not null;

    private static InputMetadata ReadInput(IPropertySymbol property, AttributeData? attribute)
    {
        var key = ReadNamedString(attribute, "Key") ?? property.Name;
        var order = ReadNamedSingle(attribute, "Order");
        var required = property.IsRequired || FindPropertyAttribute(property, RegisteredNamespace + ".RequiredAttribute") is not null;
        var location = LooksLikeUnmarkedSecret(property, attribute) ? property.Locations.FirstOrDefault(candidate => candidate.IsInSource) : null;
        return new InputMetadata(ToParameterName(property.Name), key, property.Type, order, required, location);
    }

    private static bool LooksLikeUnmarkedSecret(IPropertySymbol property, AttributeData? attribute) =>
        property.Type.SpecialType == SpecialType.System_String &&
        SecretNames.Any(name => property.Name.EndsWith(name, StringComparison.OrdinalIgnoreCase)) &&
        attribute?.NamedArguments.Any(argument => argument.Key is "IsSensitive" or "IsCredential") is not true;

    // The rule of ActivityClassDescriptor.DeclaredOutputs.
    private static ImmutableArray<OutputMetadata> ReadOutputs(INamedTypeSymbol result)
    {
        var isOneValue = result.TypeKind == TypeKind.Enum || IsInSystemNamespace(result) ||
            result.AllInterfaces.Any(contract => contract.SpecialType == SpecialType.System_Collections_IEnumerable) ||
            result.GetAttributes().Any(attribute => IsJsonConverter(attribute.AttributeClass));
        return EnumeratePublicProperties(result)
            .Where(property => !IsIgnored(property))
            .Select(property => new { Property = property, Attribute = FindPropertyAttribute(property, RegisteredNamespace + ".OutputAttribute") })
            .Where(candidate => candidate.Attribute is not null ||
                !isOneValue && candidate.Property.GetMethod is { DeclaredAccessibility: Accessibility.Public } &&
                !IsLeftOutOfJson(candidate.Property) && HasPath(candidate.Property))
            .Select(candidate => new OutputMetadata(candidate.Property.Name, ReadNamedString(candidate.Attribute, "Key") ?? candidate.Property.Name, candidate.Property.Type))
            .ToImmutableArray();
    }

    private static bool IsJsonConverter(INamedTypeSymbol? attribute)
    {
        for (var current = attribute; current is not null; current = current.BaseType)
            if (current.ToDisplayString() == JsonNamespace + ".JsonConverterAttribute")
                return true;
        return false;
    }

    private static bool IsInSystemNamespace(INamedTypeSymbol type)
    {
        var name = type.ContainingNamespace.ToDisplayString();
        return name == "System" || name.StartsWith("System.", StringComparison.Ordinal);
    }

    private static bool HasPath(IPropertySymbol property) =>
        FindPropertyAttribute(property, JsonNamespace + ".JsonPropertyNameAttribute") is not { } declared ||
        ReadString(declared.ConstructorArguments, 0) is { Length: > 0 } name && !name.Contains(".");

    private static bool IsLeftOutOfJson(IPropertySymbol property) =>
        FindPropertyAttribute(property, JsonNamespace + ".JsonIgnoreAttribute") is { } ignore &&
        // JsonIgnoreCondition.Always, which is also what an attribute without a condition means.
        ignore.NamedArguments.Where(argument => argument.Key == "Condition").All(argument => argument.Value.Value is 1);

    private static void WarnAboutSecrets(SourceProductionContext context, ImmutableArray<ActivityMetadata> activities)
    {
        foreach (var input in activities.SelectMany(activity => activity.Inputs))
            if (input.UnmarkedSecret is { } secret)
                context.ReportDiagnostic(Diagnostic.Create(UnmarkedSecret, secret, input.Key));
    }

    private static void Emit(SourceProductionContext context, ImmutableArray<ActivityMetadata> candidates)
    {
        if (candidates.IsDefaultOrEmpty)
            return;

        var ordered = candidates
            .OrderBy(candidate => candidate.MethodName, StringComparer.Ordinal)
            .ThenBy(candidate => candidate.ActivityDisplayName, StringComparer.Ordinal)
            .ToArray();
        var invalid = new HashSet<ActivityMetadata>();

        foreach (var candidate in ordered)
        {
            var error = Validate(candidate);
            if (error is null)
                continue;

            invalid.Add(candidate);
            context.ReportDiagnostic(Diagnostic.Create(
                UnsupportedShape,
                candidate.Location,
                candidate.ActivityDisplayName,
                error));
        }

        foreach (var group in ordered.GroupBy(candidate => candidate.MethodName, StringComparer.Ordinal))
        {
            var duplicates = group.ToArray();
            if (duplicates.Length < 2)
                continue;

            foreach (var duplicate in duplicates)
                invalid.Add(duplicate);

            context.ReportDiagnostic(Diagnostic.Create(
                DuplicateFacade,
                duplicates[1].Location,
                group.Key,
                duplicates[0].ActivityDisplayName,
                duplicates[1].ActivityDisplayName));
        }

        var valid = ordered.Where(candidate => !invalid.Contains(candidate)).ToArray();
        if (valid.Length == 0)
            return;

        context.AddSource(GeneratedHintName, SourceText.From(Render(valid), Encoding.UTF8));
    }

    private static string? Validate(ActivityMetadata activity)
    {
        if (activity.ActivityType.ContainingType is not null || activity.ActivityType.IsGenericType)
            return "activity types must be top-level and non-generic";
        if (!SyntaxFacts.IsValidIdentifier(activity.MethodName))
            return $"method name '{activity.MethodName}' is not a valid C# identifier";
        if (string.IsNullOrWhiteSpace(activity.VersionId))
            return "activity version id must not be empty";
        if (!IsSupportedType(activity.ResultType))
            return "result type must be a closed, non-pointer CLR type";

        var orderedInputs = OrderInputs(activity.Inputs).ToArray();
        if (orderedInputs.Any(input => input.Order < 0))
            return "input order values must be non-negative";
        if (orderedInputs.Any(input => input.Name == "nodeId"))
            return "input parameter name 'nodeId' is reserved by the generated call facade";

        var inputError = ValidateMembers(
            orderedInputs.Select(input => new MemberShape(input.Name, input.Key, input.Type)),
            "input");
        if (inputError is not null)
            return inputError;

        return ValidateMembers(
            activity.Outputs.Select(output => new MemberShape(output.Name, output.Key, output.Type)),
            "output");
    }

    private static string? ValidateMembers(IEnumerable<MemberShape> members, string kind)
    {
        var materialized = members.ToArray();
        var namedKeyError = ValidateNamedKeys(materialized.Select(member => new NamedKey(member.Name, member.Key)), kind);
        if (namedKeyError is not null)
            return namedKeyError;
        return materialized.Any(member => !IsSupportedType(member.Type))
            ? $"{kind} types must be closed, non-pointer CLR types"
            : null;
    }

    private static string? ValidateNamedKeys(IEnumerable<NamedKey> members, string kind)
    {
        var materialized = members.ToArray();
        if (materialized.Any(member => !SyntaxFacts.IsValidIdentifier(member.Name)))
            return $"every {kind} name must be a valid C# identifier";
        if (materialized.Any(member => string.IsNullOrWhiteSpace(member.Key)))
            return $"every {kind} stable key must be non-empty";
        if (materialized.Select(member => member.Name).Distinct(StringComparer.Ordinal).Count() != materialized.Length)
            return $"{kind} names must be unique";
        if (materialized.Select(member => member.Key).Distinct(StringComparer.Ordinal).Count() != materialized.Length)
            return $"{kind} stable keys must be unique";
        return null;
    }

    private static bool IsSupportedType(ITypeSymbol? type)
    {
        if (type is null || type.TypeKind is TypeKind.Error or TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.TypeParameter)
            return false;
        if (type.SpecialType == SpecialType.System_Void)
            return false;

        return type switch
        {
            IArrayTypeSymbol array => IsSupportedType(array.ElementType),
            INamedTypeSymbol named => !named.IsUnboundGenericType && named.TypeArguments.All(IsSupportedType),
            _ => true
        };
    }

    private static string Render(IReadOnlyCollection<ActivityMetadata> activities)
    {
        var source = new StringBuilder();
        source.AppendLine("// <auto-generated/>");
        source.AppendLine("#nullable enable");
        source.AppendLine();
        source.AppendLine("namespace Elsa.Workflows;");
        source.AppendLine();
        // Internal: every project that writes workflows generates its own, and one can reference another.
        source.AppendLine("internal static partial class ActivityCallExtensions");
        source.AppendLine("{");

        var activityIndex = 0;
        foreach (var activity in activities)
        {
            if (activityIndex++ > 0)
                source.AppendLine();
            RenderMethod(source, activity);
        }

        source.AppendLine("}");

        foreach (var activity in activities)
        {
            source.AppendLine();
            RenderCallHandle(source, activity);
            source.AppendLine();
            RenderOutputs(source, activity);
        }

        return source.ToString();
    }

    private static void RenderMethod(StringBuilder source, ActivityMetadata activity)
    {
        var inputs = OrderInputs(activity.Inputs).ToArray();
        var names = new HashSet<string>(inputs.Select(input => input.Name), StringComparer.Ordinal) { "nodeId" };
        var sequence = ReserveIdentifier(names, "sequence");
        var call = ReserveIdentifier(names, "call");
        var inputBuilder = ReserveIdentifier(names, "inputs");
        source.Append("    public static ").Append(activity.CallTypeName).Append(' ').Append(activity.MethodName).AppendLine("(");
        source.Append("        this global::Elsa.Workflows.ISequenceBuilder ").Append(sequence).AppendLine(",");
        foreach (var input in inputs)
        {
            // An input that takes null accepts both a string and a string? value. Only an unannotated type argument allows that.
            var acceptsNull = input.Type is { IsReferenceType: true, NullableAnnotation: NullableAnnotation.Annotated };
            if (acceptsNull)
                source.AppendLine("#nullable disable annotations");
            source.Append("        global::Elsa.Workflows.ActivityArgument<")
                .Append(DisplayType(input.Type)).Append("> ").Append(input.Name);
            if (!input.IsRequired)
                source.Append(" = default");
            source.AppendLine(",");
            if (acceptsNull)
                source.AppendLine("#nullable restore annotations");
        }
        source.AppendLine("        string? nodeId = null)");
        source.AppendLine("    {");
        source.Append("        if (").Append(sequence).AppendLine(" is null)");
        source.Append("            throw new global::System.ArgumentNullException(nameof(").Append(sequence).AppendLine("));");
        source.AppendLine();
        source.Append("        var ").Append(call).Append(" = ").Append(sequence).Append(".Add<").Append(DisplayType(activity.ActivityType)).Append(", ")
            .Append(DisplayType(activity.ResultType)).AppendLine(">(");
        source.Append("            ").Append(SymbolDisplay.FormatLiteral(activity.VersionId, quote: true));
        if (inputs.Length == 0)
        {
            source.AppendLine(", nodeId: nodeId);");
        }
        else
        {
            source.AppendLine(",");
            source.Append("            ").Append(inputBuilder).AppendLine(" =>");
            source.AppendLine("            {");
            foreach (var input in inputs)
            {
                source.Append("                ").Append(inputBuilder).Append(".Set(")
                    .Append(SymbolDisplay.FormatLiteral(input.Key, quote: true)).Append(", ").Append(input.Name).AppendLine(");");
            }
            source.AppendLine("            },");
            source.AppendLine("            nodeId);");
        }
        source.Append("        return new ").Append(activity.CallTypeName).Append('(').Append(call).AppendLine(");");
        source.AppendLine("    }");
    }

    private static string ReserveIdentifier(HashSet<string> names, string name)
    {
        while (!names.Add(name))
            name = "_" + name;
        return name;
    }

    private static void RenderCallHandle(StringBuilder source, ActivityMetadata activity)
    {
        var resultType = DisplayType(activity.ResultType);
        source.Append("internal sealed class ").Append(activity.CallTypeName).AppendLine();
        source.AppendLine("{");
        source.Append("    private readonly global::Elsa.Workflows.ActivityCall<")
            .Append(resultType).AppendLine("> _call;");
        source.AppendLine();
        source.Append("    internal ").Append(activity.CallTypeName)
            .Append("(global::Elsa.Workflows.ActivityCall<").Append(resultType).AppendLine("> call)");
        source.AppendLine("    {");
        source.AppendLine("        _call = call;");
        source.Append("        Outputs = new ").Append(activity.OutputsTypeName).AppendLine("(call);");
        source.AppendLine("    }");
        source.AppendLine();
        source.Append("    public global::Elsa.Workflows.ActivityResultSource<")
            .Append(resultType).AppendLine("> Result => _call.Result;");
        source.Append("    public ").Append(activity.OutputsTypeName).AppendLine(" Outputs { get; }");
        source.AppendLine("}");
    }

    private static void RenderOutputs(StringBuilder source, ActivityMetadata activity)
    {
        var resultType = DisplayType(activity.ResultType);
        source.Append("internal sealed class ").Append(activity.OutputsTypeName).AppendLine();
        source.AppendLine("{");
        source.Append("    private readonly global::Elsa.Workflows.ActivityCall<")
            .Append(resultType).AppendLine("> _call;");
        source.AppendLine();
        source.Append("    internal ").Append(activity.OutputsTypeName)
            .Append("(global::Elsa.Workflows.ActivityCall<").Append(resultType)
            .AppendLine("> call) => _call = call;");

        foreach (var output in activity.Outputs.OrderBy(output => output.Name, StringComparer.Ordinal))
        {
            source.AppendLine();
            source.Append("    public global::Elsa.Workflows.ActivityResultSource<")
                .Append(DisplayType(output.Type)).Append("> ").Append(output.Name).Append(" => _call.Output<")
                .Append(DisplayType(output.Type)).Append(">(").Append(SymbolDisplay.FormatLiteral(output.Key, quote: true)).AppendLine(");");
        }

        source.AppendLine("}");
    }

    private static string DisplayType(ITypeSymbol? type) => type!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    private static IOrderedEnumerable<InputMetadata> OrderInputs(IEnumerable<InputMetadata> inputs) => inputs
        .OrderByDescending(input => input.IsRequired)
        .ThenBy(input => input.Order);

    private static bool IsAttribute(AttributeData attribute, string metadataName) =>
        string.Equals(attribute.AttributeClass?.ToDisplayString(), metadataName, StringComparison.Ordinal);

    private static string ReadString(ImmutableArray<TypedConstant> arguments, int index) =>
        index < arguments.Length ? arguments[index].Value as string ?? string.Empty : string.Empty;

    private static string? ReadNamedString(AttributeData? attribute, string name) =>
        attribute?.NamedArguments.FirstOrDefault(candidate => candidate.Key == name).Value.Value as string;

    private static float ReadNamedSingle(AttributeData? attribute, string name)
    {
        var value = attribute?.NamedArguments.FirstOrDefault(candidate => candidate.Key == name).Value.Value;
        return value is float number ? number : 0;
    }

    private static string ToParameterName(string propertyName) => propertyName.Length == 0
        ? propertyName
        : char.ToLowerInvariant(propertyName[0]) + propertyName.Substring(1);

    private static string ResolveActivityVersionId(string activityTypeKey, string version)
    {
        if (!IsSemVer(version) || string.IsNullOrWhiteSpace(activityTypeKey))
            return string.Empty;

        return ActivityStableIdFormula.VersionId(activityTypeKey, version);
    }

    private static string ResolveActivityVersion(INamedTypeSymbol activityType)
    {
        if (FindTypeAttribute(activityType, RegisteredNamespace + ".VersionAttribute") is { } declared)
            return ReadString(declared.ConstructorArguments, 0);

        var informational = activityType.ContainingAssembly.GetAttributes()
            .FirstOrDefault(candidate => IsAttribute(candidate, InformationalVersionAttributeName));
        if (informational is not null)
        {
            var value = ReadString(informational.ConstructorArguments, 0);
            if (IsSemVer(value))
                return value;
        }

        var identityVersion = activityType.ContainingAssembly.Identity.Version;
        return $"{identityVersion.Major}.{identityVersion.Minor}.{Math.Max(identityVersion.Build, 0)}";
    }

    private static bool IsSemVer(string version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return false;

        var buildSeparator = version.IndexOf('+');
        if (buildSeparator >= 0 && !AreValidIdentifiers(version.Substring(buildSeparator + 1), allowNumericLeadingZero: true))
            return false;

        var withoutBuild = buildSeparator < 0 ? version : version.Substring(0, buildSeparator);
        var dashIndex = withoutBuild.IndexOf('-');
        if (dashIndex >= 0 && !AreValidIdentifiers(withoutBuild.Substring(dashIndex + 1), allowNumericLeadingZero: false))
            return false;

        var parts = (dashIndex < 0 ? withoutBuild : withoutBuild.Substring(0, dashIndex)).Split('.');
        return parts.Length == 3 && parts.All(part =>
            IsValidNumericIdentifier(part) && int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out _));
    }

    private static bool IsValidNumericIdentifier(string value) =>
        value.Length > 0 && value.All(IsAsciiDigit) && (value.Length == 1 || value[0] != '0');

    private static bool AreValidIdentifiers(string value, bool allowNumericLeadingZero) => value
        .Split('.')
        .All(identifier => identifier.Length > 0 &&
                           identifier.All(IsAsciiIdentifierCharacter) &&
                           (allowNumericLeadingZero || !identifier.All(IsAsciiDigit) || IsValidNumericIdentifier(identifier)));

    private static bool IsAsciiDigit(char character) => character is >= '0' and <= '9';

    private static bool IsAsciiIdentifierCharacter(char character) =>
        character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-';

    private sealed class ActivityMetadata
    {
        public ActivityMetadata(
            INamedTypeSymbol activityType,
            string methodName,
            string versionId,
            ITypeSymbol? resultType,
            ImmutableArray<InputMetadata> inputs,
            ImmutableArray<OutputMetadata> outputs,
            Location location)
        {
            ActivityType = activityType;
            MethodName = methodName;
            VersionId = versionId;
            ResultType = resultType;
            Inputs = inputs;
            Outputs = outputs;
            Location = location;
        }

        public INamedTypeSymbol ActivityType { get; }
        public string MethodName { get; }
        public string VersionId { get; }
        public ITypeSymbol? ResultType { get; }
        public ImmutableArray<InputMetadata> Inputs { get; }
        public ImmutableArray<OutputMetadata> Outputs { get; }
        public Location Location { get; }
        public string ActivityDisplayName => ActivityType.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        public string CallTypeName => MethodName + "Call";
        public string OutputsTypeName => MethodName + "OutputSources";
    }

    private sealed class InputMetadata
    {
        public InputMetadata(string name, string key, ITypeSymbol? type, float order, bool isRequired, Location? unmarkedSecret)
        {
            Name = name;
            Key = key;
            Type = type;
            Order = order;
            IsRequired = isRequired;
            UnmarkedSecret = unmarkedSecret;
        }

        public string Name { get; }
        public string Key { get; }
        public ITypeSymbol? Type { get; }
        public float Order { get; }
        public bool IsRequired { get; }

        /// <summary>Where the source declares an input that looks like a secret and isn't marked as one.</summary>
        public Location? UnmarkedSecret { get; }
    }

    private sealed class OutputMetadata
    {
        public OutputMetadata(string name, string key, ITypeSymbol? type)
        {
            Name = name;
            Key = key;
            Type = type;
        }

        public string Name { get; }
        public string Key { get; }
        public ITypeSymbol? Type { get; }
    }

    private sealed class MemberShape
    {
        public MemberShape(string name, string key, ITypeSymbol? type)
        {
            Name = name;
            Key = key;
            Type = type;
        }

        public string Name { get; }
        public string Key { get; }
        public ITypeSymbol? Type { get; }
    }

    private sealed class NamedKey
    {
        public NamedKey(string name, string key)
        {
            Name = name;
            Key = key;
        }

        public string Name { get; }
        public string Key { get; }
    }

}
