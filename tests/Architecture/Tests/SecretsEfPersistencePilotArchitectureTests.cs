using System.Xml.Linq;
using Xunit;
using static Elsa.Architecture.Tests.RepoPaths;

namespace Elsa.Architecture.Tests;

/// <summary>
/// Owns the Secrets EF pilot allowlist: the exact project and source-file inventory under the pilot's paths.
/// The pilot's bounded policy is superseded, but its admitted implementation stays as the
/// reviewed starting surface; later EF replacements must extend the ratchet with their own evidence.
/// </summary>
/// <remarks>
/// Until #1878 one test here held the Secrets <c>Tooling/</c> project to being the only Secrets EF package
/// referencing a provider engine. With that project retired, no Secrets EF package carries one at all, and
/// that stronger statement is enforced by two guards rather than by naming a project:
/// <see cref="Policy_and_module_packages_stay_provider_free"/> pins the module's own declared packages, and
/// <c>EfCoreDependencyGuardTests.Every_admitted_Secrets_pilot_project_resolves_only_its_reviewed_EF_closure</c>
/// pins every admitted project's <i>resolved</i> closure in both directions — over exactly the project set
/// <see cref="Pilot_paths_and_projects_are_the_reviewed_adr_0072_allowlist"/> holds fixed.
/// </remarks>
public sealed class SecretsEfPersistencePilotArchitectureTests
{
    private static readonly string[] PolicyPackages =
    [
        "CShells",
        "CShells.Abstractions",
        "Microsoft.EntityFrameworkCore",
        "Microsoft.EntityFrameworkCore.Relational",
        "Microsoft.Extensions.Configuration.EnvironmentVariables",
        "Microsoft.Extensions.Configuration.Json",
        "Microsoft.Extensions.Hosting.Abstractions",
        "Microsoft.Extensions.Options"
    ];

    private static readonly string[] ModulePackages =
    [
        "CShells.Abstractions",
        "Elsa.Specifications.PackageManifest.Generator",
        "Microsoft.EntityFrameworkCore",
        "Microsoft.EntityFrameworkCore.Relational",
        "Microsoft.Extensions.Configuration.Abstractions",
        "Microsoft.Extensions.DependencyInjection",
        "Microsoft.Extensions.Hosting.Abstractions"
    ];

    private static readonly string[] ForbiddenProviderPackages =
    [
        "Microsoft.EntityFrameworkCore.Sqlite",
        "Microsoft.EntityFrameworkCore.SqlServer",
        "MySql.EntityFrameworkCore",
        "Npgsql.EntityFrameworkCore.PostgreSQL"
    ];

    private static readonly string[] PilotSources =
    [
        "foundation/Persistence/src/EntityFrameworkCore/AssemblyInfo.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfConnectionDefaults.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfPostgresConnectionDefaults.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfPostgreSqlDataSourceInterceptor.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfPostgresSearchPath.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfDatabaseClock.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfDatabaseMigrator.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfHostConfigurationReader.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfHostProvider.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfHostStoreOptions.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfIncompatibleStoreException.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfMigrateOptions.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfMigratePolicy.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfMigrationLock.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfMigrationsHistory.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfModuleAttribute.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfModuleBinding.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfModuleCatalog.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfModuleDescriptor.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfModuleMigrator.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfOrdinalCollation.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfPayloadCodec.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfPayloadColumns.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfPayloadCompression.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfPayloadCompressionOptions.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfPayloadCompressionOptionsExtension.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfPayloadCompressionSettings.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfPendingMigrationsException.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfPersistenceCommand.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfPersistenceResourceParticipantAttribute.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfPostMigrationActions.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfPostMigrationRequiredException.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfProviderBindingValidator.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfProviderGuard.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfProviderNames.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfRelationalExceptionClassifier.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfRelationalIdentity.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfRelationalModelSource.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfRelationalProviderBinding.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSchema.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSchemaChain.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSchemaContentAddressedAttribute.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSchemaContentAttribute.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSchemaFamilyAttribute.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSchemaFinalization.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSchemaIntegrityAttribute.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSchemaMigrationsAssembly.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSchemaOptionsExtension.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSchemaRowContent.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSchemaUpcasterAttribute.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSchemaVersion.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSchemaVersionMaterializationInterceptor.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSchemaVersionSkewException.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSchemaWriteRefusedException.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfServerDriverInterceptor.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSessionResetInterceptor.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSettingsSection.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSharedTransaction.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSourceModel.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSourceRevisions.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSqliteMigrationLock.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfSqliteSerialOpenInterceptor.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfWriteConflict.cs",
        "foundation/Persistence/src/EntityFrameworkCore/EfWriteRetry.cs",
        "foundation/Persistence/src/EntityFrameworkCore/ExpandOnlyMigrationFamilies.cs",
        "foundation/Persistence/src/EntityFrameworkCore/ExpandOnlyMigrationGuard.cs",
        "foundation/Persistence/src/EntityFrameworkCore/ExpandOnlyMigrationOptOutAttribute.cs",
        "foundation/Persistence/src/EntityFrameworkCore/IEfMigrationPrecondition.cs",
        "foundation/Persistence/src/EntityFrameworkCore/HostMigration/ElsaMigrationHostExtensions.cs",
        "foundation/Persistence/src/EntityFrameworkCore/HostMigration/ElsaMigrationOutcome.cs",
        "foundation/Persistence/src/EntityFrameworkCore/HostMigration/IElsaStoreMigration.cs",
        "foundation/Persistence/src/EntityFrameworkCore/HostMigration/ShellMigrationRun.cs",
        "foundation/Persistence/src/EntityFrameworkCore/IEfPostMigrationAction.cs",
        "foundation/Persistence/src/EntityFrameworkCore/IEfSchemaUpcaster.cs",
        "foundation/Persistence/src/EntityFrameworkCore/IEfSchemaVersionedContext.cs",
        "foundation/Persistence/src/EntityFrameworkCore/ResourceResolution/EfPersistencePreparation.cs",
        "foundation/Persistence/src/EntityFrameworkCore/ResourceResolution/PersistenceConfigurationAdapter.cs",
        "foundation/Persistence/src/EntityFrameworkCore/ResourceResolution/PersistenceResourceModels.cs",
        "foundation/Persistence/src/EntityFrameworkCore/ResourceResolution/PersistenceResourceResolver.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaBackfill/EfSchemaBackfill.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaBackfill/EfSchemaBackfillFinish.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaBackfill/EfSchemaBackfillOptions.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaBackfill/EfSchemaBackfillPasses.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaBackfill/EfSchemaBackfillRun.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaBackfill/EfSchemaBackfillScope.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaBackfill/EfSchemaBackfillSettle.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaBackfill/EfSchemaBackfillStatusBoard.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaBackfill/EfSchemaStampedTable.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaBackfill/IEfSchemaRowRewriter.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaFinalization/EfContractingMigrationCheck.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaFinalization/EfContractingMigrationRefusedException.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaFinalization/EfInsertIfAbsent.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaFinalization/EfSchemaActivationRefusedException.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaFinalization/EfSchemaFamilyWritesRefusedException.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaFinalization/EfSchemaFinalizationCheck.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaFinalization/EfSchemaFinalizationGatesExtensions.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaFinalization/EfSchemaFinalizationOptions.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaFinalization/EfSchemaFinalizationRows.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaFinalization/EfSchemaFinalizationStore.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaFinalization/EfSchemaModuleFamilies.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaFinalization/EfSchemaModuleGate.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaFinalization/EfSchemaWriteGateInterceptor.cs",
        "foundation/Persistence/src/EntityFrameworkCore/SchemaFinalization/IEfSchemaBackfillStatusSource.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfCandidateEnvironmentInputsAttribute.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfCandidateEnvironmentInspectionContract.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfCandidateEnvironmentInspectionOperation.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfCandidateInspectionContract.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfCandidateInspectionOperation.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfMigrationPlan.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfModuleOrder.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfMySqlIdempotentScript.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfPersistenceParticipantCatalog.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfPersistenceResourceValidator.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfPostgreSqlScript.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfProviderAgreement.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfSqlServerScript.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfToolingConfigurationContext.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfToolingContextContract.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfToolingContextOperation.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfToolingContract.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfToolingExitCode.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfToolingFleet.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfToolingHost.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfToolingShellDefaultsAttribute.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfToolingShellDefaultsDeclaration.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/EfToolingTargetSelection.cs",
        "foundation/Persistence/src/EntityFrameworkCore/Tooling/IEfToolingShellDefaults.cs",
        "foundation/Persistence/src/EntityFrameworkCore/UnicodeOrdinalCasingTable.Generated.cs",
        "foundation/Persistence/src/EntityFrameworkCore/UnicodeOrdinalCasingTable.cs",
        "foundation/Persistence/src/EntityFrameworkCore/UsesEfModuleAttribute.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/AssemblyInfo.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/DependencyInjection/SecretsEntityFrameworkCoreRegistration.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Entities/SecretRecord.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/SecretRecordConfiguration.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/SecretsDbContext.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/SecretsEfModule.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/SecretsEntityFrameworkCoreFeature.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/SecretsMySqlDbContext.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/SecretsPostgreSqlDbContext.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/SecretsSqlServerDbContext.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/SecretsSqliteDbContext.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Stores/EfSecretRecordStore.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Stores/SecretRecordMapper.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Stores/SecretRevisionMapper.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Stores/SecretsEfJson.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Stores/SecretsSearchKeys.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Stores/SecretsUnicodeOrdinalIgnoreCaseV1.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/BindingDriftTests/EfRelationalProviderBindingDriftTests.Reuse.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/BindingDriftTests/EfRelationalProviderBindingDriftTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/BackfillScenario.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/BackfillWithdrawalRace.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/CommandCaptureInterceptor.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/ConfigurationServices.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/ContractingModule.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/ContractingPairModule.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/ContractingSeedScenarios.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/DiagnosticsPersistenceBindingTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfConnectionDefaultsTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfContractingMigrationRefusalTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfDatabaseMigratorTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfHostConfigurationReaderTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfHostProviderTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfMigrateOptionsTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfMigrationsHistoryTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfOrdinalCollationTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfPayloadCodecTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfPayloadColumnsTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfPayloadCompressionSettingsTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfPersistenceCommandTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfPostMigrationActionsTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfPostgresConnectionDefaultsTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfProviderBindingValidatorTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfProviderGuardTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfRelationalExceptionClassifierTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfRelationalIdentityTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfRelationalModelInitializationTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfRelationalProviderBindingTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfSchemaBackfillOptionsTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfSchemaBackfillTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfSchemaChainStoreTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfSchemaChainTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfSchemaFamilyCatalogAcrossAssembliesTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfSchemaFinalizationInterleavingTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfSchemaFinalizationStoreTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfSchemaFinalizationTestFilter.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfSchemaFinalizationTestSupport.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfSchemaModuleGateTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfSchemaTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfSchemaUpcasterFixtureSupport.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfSchemaVersionMaterializationInterceptorTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfSchemaVersionSkewTestSupport.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfSchemaVersionTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfSchemaWriteGateInterceptorTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfSchemaWriteRefusedExceptionTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfSqliteSerialOpenInterceptorTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfSqliteSerialOpenStressTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfToolingConfigurationContextTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfToolingIncompatibleStoreTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfToolingTargetSelectionTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/EfWriteRetryTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/FakeFleet.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/FinalizationInsert.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/MigrateElsaTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/MigrationsAssemblyAssert.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/PersistenceConfigurationAdapterTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/PersistenceResolutionEvidenceTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/PersistenceResourceResolverTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/PersistenceResourceValidationTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/ProviderFailures.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/SchemaChains.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/SchemaGateSupport.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/SharedPersistenceLayoutTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/SourceRevisionSchemaFamilyTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/SourceRevisionTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/SqliteMigrationLockRow.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/StartupInsertRace.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/SyntheticOrders.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/TemporarySqliteDatabase.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/TemporarySqliteDatabaseTests.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/UnorderedRowLimitGuard.cs",
        "foundation/Persistence/tests/EntityFrameworkCore/Tests/UnorderedRowLimitGuardTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/MySql/Tests/MySqlContainerFixture.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/MySql/Tests/MySqlEfSecretRecordStoreTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/PostgreSql/PackageFeedProbe/Program.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/PostgreSql/Tests/PostgreSqlEfSecretRecordStoreTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/PostgreSql/Tests/PostgreSqlSecretsShellJourneyTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/PostgreSql/Tests/PostgresContainerFixture.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/PostgreSql/Tests/SecretsPackageFeedProbeTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/PostgreSql/Tests/Support/SecretsPackageFeedProbeRunner.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/SqlServer/Tests/SqlServerContainerFixture.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/SqlServer/Tests/SqlServerEfSecretRecordStoreTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SecretsEfModuleMigrationTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SecretsEntityFrameworkCoreFeatureTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SecretsEntityFrameworkCoreShellReloadTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SecretsFeatureKeySettingsShellTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SecretsHostCatalog.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SecretsPersistenceCompositionTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SecretsPersistenceHostJourneyTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SecretsSearchKeysTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SqliteEfSecretRecordStoreContractTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SqliteEfSecretRecordStoreTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/Support/PersistenceCliProcessRunner.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/Support/SecretKeyLimitScenario.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/Support/SecretNameReuseScenario.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/Support/SecretRecordScenarios.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/Support/StoredSecrets.cs",
    ];

    [Fact]
    public void Pilot_paths_and_projects_are_the_reviewed_adr_0072_allowlist()
    {
        Assert.Equal(
            [
                "foundation/Persistence/src/EntityFrameworkCore/",
                "modules/Secrets/src/Persistence/EntityFrameworkCore/",
                "foundation/Persistence/tests/EntityFrameworkCore/BindingDriftTests/",
                "foundation/Persistence/tests/EntityFrameworkCore/Tests/",
                "modules/Secrets/tests/Persistence/EntityFrameworkCore/"
            ],
            EfCoreDependencyGuardTests.Adr0072SecretsEfPilot.SurfacePathPrefixes);

        var projects = EfCoreDependencyGuardTests.Adr0072SecretsEfPilot.SurfacePathPrefixes
            .SelectMany(prefix => Directory.EnumerateFiles(
                RepoPath(prefix.TrimEnd('/').Split('/')), "*.csproj", SearchOption.AllDirectories))
            .Select(path => Path.GetRelativePath(RepoRoot, path).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(path => !IsBuildOutput(path))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(EfCoreDependencyGuardTests.Adr0072SecretsEfPilot.ProjectPaths.Order(StringComparer.Ordinal), projects);
    }

    [Fact]
    public void Policy_and_module_packages_stay_provider_free()
    {
        var policy = PackageIncludes(RepoPath("foundation", "Persistence", "src", "EntityFrameworkCore", "Elsa.Persistence.EntityFrameworkCore.csproj"));
        var module = PackageIncludes(RepoPath("modules", "Secrets", "src", "Persistence", "EntityFrameworkCore", "Elsa.Secrets.Persistence.EntityFrameworkCore.csproj"));

        Assert.Equal(PolicyPackages, policy);
        Assert.Equal(ModulePackages, module);
        Assert.Empty(policy.Intersect(ForbiddenProviderPackages, StringComparer.Ordinal));
        Assert.Empty(module.Intersect(ForbiddenProviderPackages, StringComparer.Ordinal));
    }

    [Fact]
    public void PostgreSql_shell_proof_supplies_exactly_one_relational_provider_package()
    {
        var packages = PackageIncludes(RepoPath(
            "modules", "Secrets", "tests", "Persistence", "EntityFrameworkCore", "PostgreSql", "Tests", "Elsa.Secrets.Persistence.EntityFrameworkCore.PostgreSql.Tests.csproj"));

        Assert.Equal(
            ["Npgsql.EntityFrameworkCore.PostgreSQL"],
            packages.Intersect(ForbiddenProviderPackages, StringComparer.Ordinal));
    }

    [Fact]
    public void MySql_shell_proof_supplies_exactly_one_relational_provider_package()
    {
        var packages = PackageIncludes(RepoPath(
            "modules", "Secrets", "tests", "Persistence", "EntityFrameworkCore", "MySql", "Tests", "Elsa.Secrets.Persistence.EntityFrameworkCore.MySql.Tests.csproj"));

        Assert.Equal(
            ["MySql.EntityFrameworkCore"],
            packages.Intersect(ForbiddenProviderPackages, StringComparer.Ordinal));
    }

    [Fact]
    public void Package_feed_probe_has_one_provider_and_no_compile_time_secrets_ef_module_reference()
    {
        var projectPath = RepoPath(
            "modules", "Secrets", "tests", "Persistence", "EntityFrameworkCore", "PostgreSql", "PackageFeedProbe", "Elsa.Secrets.Persistence.EntityFrameworkCore.PostgreSql.PackageFeedProbe.csproj");
        var project = XDocument.Load(projectPath);
        var packages = project.Descendants("PackageReference")
            .Select(element => element.Attribute("Include")?.Value)
            .OfType<string>()
            .Order(StringComparer.Ordinal)
            .ToArray();
        var projects = project.Descendants("ProjectReference")
            .Select(element => element.Attribute("Include")?.Value)
            .OfType<string>()
            .ToArray();

        Assert.Equal(
            ["Npgsql.EntityFrameworkCore.PostgreSQL"],
            packages.Intersect(ForbiddenProviderPackages, StringComparer.Ordinal));
        Assert.DoesNotContain(
            projects,
            reference => reference.Contains("Secrets\\Persistence\\EntityFrameworkCore", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Module_package_declares_host_integrated_nuplane_loading()
    {
        var projectPath = RepoPath(
            "modules", "Secrets", "src", "Persistence", "EntityFrameworkCore", "Elsa.Secrets.Persistence.EntityFrameworkCore.csproj");
        var project = XDocument.Load(projectPath);
        var metadataItem = Assert.Single(project.Descendants("None"), element =>
            string.Equals(element.Attribute("Update")?.Value, "nuplane.json", StringComparison.Ordinal));
        Assert.Equal("true", metadataItem.Attribute("Pack")?.Value);
        Assert.Equal("/", metadataItem.Attribute("PackagePath")?.Value);

        using var metadata = System.Text.Json.JsonDocument.Parse(File.ReadAllText(
            RepoPath("modules", "Secrets", "src", "Persistence", "EntityFrameworkCore", "nuplane.json")));
        var loading = metadata.RootElement.GetProperty("loading");
        Assert.Equal("HostIntegrated", loading.GetProperty("loadMode").GetString());
        Assert.Equal("DependencyClosure", loading.GetProperty("scope").GetString());
    }

    [Fact]
    public void Pilot_sources_are_the_exact_reviewed_inventory()
    {
        var actual = EfCoreDependencyGuardTests.Adr0072SecretsEfPilot.SurfacePathPrefixes
            .SelectMany(prefix => Directory.EnumerateFiles(RepoPath(prefix.TrimEnd('/').Split('/')), "*.cs", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(RepoRoot, path).Replace(Path.DirectorySeparatorChar, '/')))
            // Generated, under a new timestamp each time.
            .Where(path => !IsBuildOutput(path) && !path.StartsWith("modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(PilotSources.Order(StringComparer.Ordinal), actual);
    }

    [Fact]
    public void Workbench_enables_the_secrets_ef_module_by_default()
    {
        var workbench = XDocument.Load(RepoPath("hosts", "src", "Elsa.Workbench.Host", "Elsa.Workbench.Host.csproj"));
        var references = workbench.Descendants("ProjectReference")
            .Select(element => element.Attribute("Include")?.Value)
            .OfType<string>()
            .ToArray();
        Assert.Contains(
            references,
            reference => reference.Contains("Secrets.Persistence.EntityFrameworkCore", StringComparison.OrdinalIgnoreCase)
                         && !reference.Contains("Tooling", StringComparison.OrdinalIgnoreCase));

        // EF is the only Secrets persistence family.
        foreach (var relative in new[]
                 {
                     "hosts/src/Elsa.Workbench.Host/shells.json",
                     "docker/compose/elsa-workbench.shells.json"
                 })
        {
            Assert.True(
                DefaultShellFeatures(relative).Contains("SecretsEntityFrameworkCore"),
                $"{relative} must enable SecretsEntityFrameworkCore as the default Secrets store.");
        }
    }

    private static HashSet<string> DefaultShellFeatures(string relative)
    {
        using var document = System.Text.Json.JsonDocument.Parse(
            File.ReadAllText(RepoPath(relative.Split('/'))),
            new System.Text.Json.JsonDocumentOptions
            {
                CommentHandling = System.Text.Json.JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
        return document.RootElement
            .GetProperty("CShells").GetProperty("Shells").GetProperty("default").GetProperty("Features")
            .EnumerateObject()
            .Select(property => property.Name)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static IReadOnlyList<string> PackageIncludes(string csproj) =>
        XDocument.Load(csproj)
            .Descendants("PackageReference")
            .Select(element => element.Attribute("Include")?.Value)
            .OfType<string>()
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static string RepoPath(params string[] segments) => Path.Join([RepoRoot, ..segments]);
}
