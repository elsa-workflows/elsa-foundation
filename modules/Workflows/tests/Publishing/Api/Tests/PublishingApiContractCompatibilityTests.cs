using Elsa.Workflows.Publishing.Api;
using Elsa.Workflows.Publishing.Api.Models;
using Elsa.Workflows.Publishing.Api.Requests;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Elsa.Workflows.Publishing.Api.Tests;

/// <summary>
/// Compile-time and reflection checks for the Publishing API wire contract.
/// The explicit list is the tripwire: adding, removing, or changing a public request/response
/// member requires a deliberate compatibility decision rather than silently changing wire API.
/// </summary>
public sealed class PublishingApiContractCompatibilityTests
{
    private static readonly Type[] ContractTypes = PublishingApiContractSurface.ContractTypes;

    [Fact]
    public void Every_contract_type_is_publicly_exported_by_the_api_assembly()
    {
        // Moving slot reads to Runtime.Api retired the three publishing read contracts while
        // keeping PublicationSlotView for the unpublish/restore lifecycle commands. #1625 then added
        // GetPublicationRecord, the request for the Publishing-owned read of one journal record, and #1659 added
        // PublicationSlotOwnerView, the nullable targetSlotOwner the workflow preflight view carries.
        // #2862 adds module-neutral Test Drive discovery, selection, status, stop and wait delivery contracts.
        // Reviewed publication-slot unpublish adds a path-bound command contract with a mandatory slot revision.
        // Published activity-version Test Runs add the version start request and its path-bound idempotency lookup.
        // Both workflow preflights answer with the same PublicationPreflightView, so the snapshot view is gone.
        Assert.Equal(81, ContractTypes.Length);

        var apiAssembly = typeof(WorkflowsPublishingApiFeature).Assembly;

        Assert.Equal("Elsa.Workflows.Publishing.Api", apiAssembly.GetName().Name);

        foreach (var contractType in ContractTypes)
        {
            Assert.Same(apiAssembly, contractType.Assembly);
            Assert.True(contractType.IsPublic, $"{contractType.FullName} must stay publicly exported.");
            Assert.Same(contractType, apiAssembly.GetType(contractType.FullName!, throwOnError: true));
        }

        // Every public type in the contract namespaces is classified as either a wire contract or an
        // implementation-only model, so a new or deleted type fails here rather than reaching
        // consumers unreviewed.
        Assert.Empty(ContractTypes.Intersect(PublishingApiContractSurface.ImplementationOnlyModelTypes));

        Assert.Equal(
            ContractTypes.Concat(PublishingApiContractSurface.ImplementationOnlyModelTypes)
                .Select(type => type.FullName).Order(StringComparer.Ordinal),
            PublishingApiContractSurface.ExportedContractNamespaceTypes()
                .Select(type => type.FullName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Contract_types_preserve_the_public_member_surface()
    {
        // These hashes are deliberately updated only with a reviewed public contract change. They
        // catch accidental constructor/property/method drift even when the type list still compiles.
        // They moved once when the contracts left the Api.Core assembly: a constructed generic type's
        // FullName embeds its arguments' assembly-qualified names, so the strings changed while the
        // JSON wire shape did not. #1659 moved both on purpose: the workflow preflight view gained the
        // trailing nullable TargetSlotOwner and PublicationSlotOwnerView joined the surface, an additive wire change.
        // #2862 adds optional start selection/action fields and twelve Test Drive wire contracts.
        // Draft Test Runs add optional Layout coordinates to the unshipped request constructor; executable behavior stays unchanged.
        // #1407 adds the nullable Descriptor init property to trigger conflicts, preserving the positional contract.
        // Published activity-version Test Runs add only the nullable SourceVersionId init property to ActivityDraftTestRunView
        // on the legacy surface; the version start and idempotency-lookup requests join the complete surface only.
        // #6002 adds ReservedVersion to activity preflight. It is omitted for ordinary activity drafts.
        // #6507 adds the optional result status, declared outputs and outcome for published graph Test Runs.
        // The constructed activity view lost DescriptorType, which no writer ever filled.
        // The version preflight issues a review token too, so both workflow preflights share one view.
        var legacyTypes = ContractTypes.Where(type => type != typeof(ActivityPublishingDiagnosticView) &&
                                                       type != typeof(ActivityPublishingProblemDetails) &&
                                                       type != typeof(ExpressionPublicationValidationDiagnosticView) &&
                                                       type != typeof(ExpressionPublicationValidationProblemDetails) &&
                                                       type != typeof(RuntimePreflightProblemDetails) &&
                                                       type != typeof(UnpublishPublicationSlotAtRevisionRequest) &&
                                                       type != typeof(StartActivityVersionTestRun) &&
                                                       type != typeof(GetActivityVersionTestRunByIdempotencyKey)).ToArray();
        var legacyHash = PublicShapeHash(legacyTypes);
        var actualHash = PublicShapeHash(ContractTypes);
        Assert.True(
            legacyHash == "a22be52ba5df1b7c3dde1eae0ff355db5d2d7c758eb7a3e5a3aeff1974517f1c",
            $"The Publishing API legacy public-shape hash changed to {legacyHash}; complete surface {actualHash}.");
        Assert.True(
            actualHash == "b2b2bfdc3ad0240cc4065fe061d021800f454c3099ad1f0444caabf3fe87dc40",
            $"The Publishing API public-shape hash changed to {actualHash}.");
    }

    [Fact]
    public void Api_assembly_does_not_reference_retired_endpoint_frameworks()
    {
        var references = typeof(WorkflowsPublishingApiFeature).Assembly.GetReferencedAssemblies();

        Assert.DoesNotContain(references, reference => reference.Name is
            "Elsa.Api.FastEndpoints" or "FastEndpoints" or "FastEndpoints.Attributes");
    }

    private static string PublicShape(Type type) => string.Join(
        "\n",
        type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(member => member.MemberType is MemberTypes.Constructor or MemberTypes.Method or MemberTypes.Property or MemberTypes.Field or MemberTypes.Event)
            .Select(member => member switch
            {
                ConstructorInfo constructor => $"ctor:{constructor}",
                MethodInfo method => $"method:{method}",
                PropertyInfo property => $"property:{property.PropertyType.FullName}:{property.Name}:{string.Join(',', property.GetIndexParameters().Select(parameter => parameter.ParameterType.FullName))}",
                FieldInfo field => $"field:{field.FieldType.FullName}:{field.Name}",
                EventInfo @event => $"event:{@event.EventHandlerType?.FullName}:{@event.Name}",
                _ => member.ToString() ?? member.Name
            })
            .Order(StringComparer.Ordinal));

    private static string PublicShapeHash(IEnumerable<Type> types)
    {
        var shape = string.Join("\n", types.OrderBy(type => type.FullName, StringComparer.Ordinal).Select(type => $"{type.FullName}\n{PublicShape(type)}"));
        // A constructed generic type's FullName embeds assembly-qualified names. Strip Version, Culture and PublicKeyToken so a
        // line-major AssemblyVersion bump (#2150) does not churn the baseline while the public surface is unchanged.
        shape = Regex.Replace(shape, @", Version=[^,\]]+, Culture=[^,\]]+, PublicKeyToken=[^,\]]+", string.Empty);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(shape))).ToLowerInvariant();
    }
}
