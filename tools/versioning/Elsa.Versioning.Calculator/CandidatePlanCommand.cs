using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elsa.Versioning.Calculator;

/// <summary>Reads a frozen candidate request and reports selected stable identities.</summary>
internal static class CandidatePlanCommand
{
    private const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        WriteIndented = true,
        NewLine = "\n"
    };

    public static string Run(GitRepository repository, string inputsPath, string sourceRef, string ledgerRef,
        string? packInputsDirectory = null, string? offlinePackages = null, CandidateConsumerFixture? consumer = null)
    {
        var inputs = ReadInputs(inputsPath);
        var source = repository.ResolveBranchTip(sourceRef);
        var ledger = repository.ResolveBranchTip(ledgerRef);
        var plan = CandidatePlan.Validate(repository, inputs.Pins, source, ledger, inputs.ApprovedPackageIds, inputs.SelectedPackageIds);
        var selection = plan.ComputeStableVersions(repository);
        consumer?.RequireComputedPins(repository, plan, selection);
        var packages = selection.Select(package => new PackageOutput(
            package.Package.PackageId, package.Package.ProjectPath, package.Package.VersionLine, package.Version.Numeric,
            package.Computation.Fingerprint, package.RequiresBuild)).ToArray();
        var buildProjects = packages.Where(package => package.RequiresBuild).Select(package => package.ProjectPath).Order(StringComparer.Ordinal).ToArray();
        var packProperties = PackProperties.RenderCandidate(plan.Pin.SourceCommit, selection.Select(package => package.Computation));
        var json = JsonSerializer.Serialize(new Result(SchemaVersion, "ga-candidate", plan.Pin, plan.ApprovedPackageIds, packages,
            buildProjects, packProperties, plan.FirstPartyPackageIds), JsonOptions) + "\n";

        if (packInputsDirectory is null)
            RecheckRefs();
        else
            CandidatePackInputs.Write(repository, plan.Pin.SourceCommit, buildProjects, packProperties, json, packInputsDirectory, RecheckRefs, offlinePackages);

        return json;

        void RecheckRefs()
        {
            var finalSource = repository.ResolveBranchTip(sourceRef);
            var finalLedger = repository.ResolveBranchTip(ledgerRef);
            if (finalSource != plan.Pin.SourceCommit)
                throw new VersionGateException("The candidate source ref moved during calculation.");
            if (finalLedger != plan.Pin.PublishStateRevision)
                throw new VersionGateException("The candidate publish-state ref moved during calculation.");
        }
    }

    private static Inputs ReadInputs(string path)
    {
        Inputs? inputs;
        try
        {
            inputs = JsonSerializer.Deserialize<Inputs>(File.ReadAllBytes(path), JsonOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException($"{path} is not a readable candidate input document: {exception.Message}", exception);
        }

        if (inputs?.SchemaVersion != SchemaVersion)
            throw new InvalidOperationException($"{path} requires candidate input schema version {SchemaVersion}.");
        if (inputs.Pins is not { DependencyMapSha256.Length: 64 } pins || !GitRepository.IsFullObjectId(pins.DependencyMapSha256) ||
            !GitRepository.IsFullObjectId(pins.SourceCommit) || !GitRepository.IsFullObjectId(pins.PublishStateRevision))
            throw new InvalidOperationException($"{path} requires a full source commit, ledger revision and dependency-map SHA-256.");
        if (inputs.ApprovedPackageIds is null || inputs.SelectedPackageIds is null)
            throw new InvalidOperationException($"{path} requires approved and selected package ID arrays.");

        return inputs;
    }

    private sealed record Inputs(int SchemaVersion, CandidatePlanPin Pins, string[] ApprovedPackageIds, string[] SelectedPackageIds);

    private sealed record Result(int SchemaVersion, string Kind, CandidatePlanPin Pins, IReadOnlyList<string> ApprovedPackageIds,
        PackageOutput[] Packages, string[] BuildProjects, string PackProperties, IReadOnlyList<string> FirstPartyPackageIds);

    private sealed record PackageOutput(string PackageId, string ProjectPath, string VersionLine, string Version, string Fingerprint, bool RequiresBuild);
}
