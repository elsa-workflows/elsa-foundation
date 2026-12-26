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
        "foundation/Persistence/src/EntityFramework/AssemblyInfo.cs",
        "foundation/Persistence/src/EntityFramework/EfConnectionDefaults.cs",
        "foundation/Persistence/src/EntityFramework/EfPostgresConnectionDefaults.cs",
        "foundation/Persistence/src/EntityFramework/EfPostgresSearchPath.cs",
        "foundation/Persistence/src/EntityFramework/EfDatabaseMigrator.cs",
        "foundation/Persistence/src/EntityFramework/EfHostConfigurationReader.cs",
        "foundation/Persistence/src/EntityFramework/EfHostProvider.cs",
        "foundation/Persistence/src/EntityFramework/EfHostStoreOptions.cs",
        "foundation/Persistence/src/EntityFramework/EfIncompatibleStoreException.cs",
        "foundation/Persistence/src/EntityFramework/EfMigrateOptions.cs",
        "foundation/Persistence/src/EntityFramework/EfMigratePolicy.cs",
        "foundation/Persistence/src/EntityFramework/EfMigrationHistoryRepository.cs",
        "foundation/Persistence/src/EntityFramework/EfMigrationIncludesAttribute.cs",
        "foundation/Persistence/src/EntityFramework/EfMigrationLock.cs",
        "foundation/Persistence/src/EntityFramework/EfMigrationsHistory.cs",
        "foundation/Persistence/src/EntityFramework/EfModuleAttribute.cs",
        "foundation/Persistence/src/EntityFramework/EfModuleBinding.cs",
        "foundation/Persistence/src/EntityFramework/EfModuleCatalog.cs",
        "foundation/Persistence/src/EntityFramework/EfModuleDescriptor.cs",
        "foundation/Persistence/src/EntityFramework/EfModuleMigrator.cs",
        "foundation/Persistence/src/EntityFramework/EfOrdinalCollation.cs",
        "foundation/Persistence/src/EntityFramework/EfPayloadCodec.cs",
        "foundation/Persistence/src/EntityFramework/EfPayloadColumns.cs",
        "foundation/Persistence/src/EntityFramework/EfPayloadCompression.cs",
        "foundation/Persistence/src/EntityFramework/EfPayloadCompressionOptions.cs",
        "foundation/Persistence/src/EntityFramework/EfPayloadCompressionOptionsExtension.cs",
        "foundation/Persistence/src/EntityFramework/EfPayloadCompressionSettings.cs",
        "foundation/Persistence/src/EntityFramework/EfPendingMigrationsException.cs",
        "foundation/Persistence/src/EntityFramework/EfPersistenceCommand.cs",
        "foundation/Persistence/src/EntityFramework/EfPersistenceResourceParticipantAttribute.cs",
        "foundation/Persistence/src/EntityFramework/EfPostMigrationActions.cs",
        "foundation/Persistence/src/EntityFramework/EfPostMigrationRequiredException.cs",
        "foundation/Persistence/src/EntityFramework/EfProviderBindingValidator.cs",
        "foundation/Persistence/src/EntityFramework/EfProviderGuard.cs",
        "foundation/Persistence/src/EntityFramework/EfProviderNames.cs",
        "foundation/Persistence/src/EntityFramework/EfRelationalExceptionClassifier.cs",
        "foundation/Persistence/src/EntityFramework/EfRelationalIdentity.cs",
        "foundation/Persistence/src/EntityFramework/EfRelationalModelSource.cs",
        "foundation/Persistence/src/EntityFramework/EfRelationalProviderBinding.cs",
        "foundation/Persistence/src/EntityFramework/EfSchema.cs",
        "foundation/Persistence/src/EntityFramework/EfSchemaChain.cs",
        "foundation/Persistence/src/EntityFramework/EfSchemaContentAddressedAttribute.cs",
        "foundation/Persistence/src/EntityFramework/EfSchemaContentAttribute.cs",
        "foundation/Persistence/src/EntityFramework/EfSchemaFamilyAttribute.cs",
        "foundation/Persistence/src/EntityFramework/EfSchemaFinalization.cs",
        "foundation/Persistence/src/EntityFramework/EfSchemaIntegrityAttribute.cs",
        "foundation/Persistence/src/EntityFramework/EfSchemaMigrationsAssembly.cs",
        "foundation/Persistence/src/EntityFramework/EfSchemaOptionsExtension.cs",
        "foundation/Persistence/src/EntityFramework/EfSchemaRowContent.cs",
        "foundation/Persistence/src/EntityFramework/EfSchemaUpcasterAttribute.cs",
        "foundation/Persistence/src/EntityFramework/EfSchemaVersion.cs",
        "foundation/Persistence/src/EntityFramework/EfSchemaVersionMaterializationInterceptor.cs",
        "foundation/Persistence/src/EntityFramework/EfSchemaVersionSkewException.cs",
        "foundation/Persistence/src/EntityFramework/EfSchemaWriteRefusedException.cs",
        "foundation/Persistence/src/EntityFramework/EfSettingsSection.cs",
        "foundation/Persistence/src/EntityFramework/EfSharedTransaction.cs",
        "foundation/Persistence/src/EntityFramework/EfSourceModel.cs",
        "foundation/Persistence/src/EntityFramework/EfSourceRevisions.cs",
        "foundation/Persistence/src/EntityFramework/EfSqliteMigrationLock.cs",
        "foundation/Persistence/src/EntityFramework/EfSqlServerIsolationInterceptor.cs",
        "foundation/Persistence/src/EntityFramework/EfSqliteSerialOpenInterceptor.cs",
        "foundation/Persistence/src/EntityFramework/EfWriteConflict.cs",
        "foundation/Persistence/src/EntityFramework/EfWriteRetry.cs",
        "foundation/Persistence/src/EntityFramework/ExpandOnlyMigrationFamilies.cs",
        "foundation/Persistence/src/EntityFramework/ExpandOnlyMigrationGuard.cs",
        "foundation/Persistence/src/EntityFramework/ExpandOnlyMigrationOptOutAttribute.cs",
        "foundation/Persistence/src/EntityFramework/IEfMigrationPrecondition.cs",
        "foundation/Persistence/src/EntityFramework/HostMigration/ElsaMigrationHostExtensions.cs",
        "foundation/Persistence/src/EntityFramework/HostMigration/ElsaMigrationOutcome.cs",
        "foundation/Persistence/src/EntityFramework/HostMigration/IElsaStoreMigration.cs",
        "foundation/Persistence/src/EntityFramework/HostMigration/ShellMigrationRun.cs",
        "foundation/Persistence/src/EntityFramework/IEfPostMigrationAction.cs",
        "foundation/Persistence/src/EntityFramework/IEfSchemaUpcaster.cs",
        "foundation/Persistence/src/EntityFramework/IEfSchemaVersionedContext.cs",
        "foundation/Persistence/src/EntityFramework/ResourceResolution/EfPersistencePreparation.cs",
        "foundation/Persistence/src/EntityFramework/ResourceResolution/PersistenceConfigurationAdapter.cs",
        "foundation/Persistence/src/EntityFramework/ResourceResolution/PersistenceResourceModels.cs",
        "foundation/Persistence/src/EntityFramework/ResourceResolution/PersistenceResourceResolver.cs",
        "foundation/Persistence/src/EntityFramework/SchemaBackfill/EfSchemaBackfill.cs",
        "foundation/Persistence/src/EntityFramework/SchemaBackfill/EfSchemaBackfillFinish.cs",
        "foundation/Persistence/src/EntityFramework/SchemaBackfill/EfSchemaBackfillOptions.cs",
        "foundation/Persistence/src/EntityFramework/SchemaBackfill/EfSchemaBackfillPasses.cs",
        "foundation/Persistence/src/EntityFramework/SchemaBackfill/EfSchemaBackfillRun.cs",
        "foundation/Persistence/src/EntityFramework/SchemaBackfill/EfSchemaBackfillScope.cs",
        "foundation/Persistence/src/EntityFramework/SchemaBackfill/EfSchemaBackfillSettle.cs",
        "foundation/Persistence/src/EntityFramework/SchemaBackfill/EfSchemaBackfillStatusBoard.cs",
        "foundation/Persistence/src/EntityFramework/SchemaBackfill/EfSchemaStampedTable.cs",
        "foundation/Persistence/src/EntityFramework/SchemaBackfill/IEfSchemaRowRewriter.cs",
        "foundation/Persistence/src/EntityFramework/SchemaFinalization/EfContractingMigrationCheck.cs",
        "foundation/Persistence/src/EntityFramework/SchemaFinalization/EfContractingMigrationRefusedException.cs",
        "foundation/Persistence/src/EntityFramework/SchemaFinalization/EfInsertIfAbsent.cs",
        "foundation/Persistence/src/EntityFramework/SchemaFinalization/EfSchemaActivationRefusedException.cs",
        "foundation/Persistence/src/EntityFramework/SchemaFinalization/EfSchemaFamilyWritesRefusedException.cs",
        "foundation/Persistence/src/EntityFramework/SchemaFinalization/EfSchemaFinalizationCheck.cs",
        "foundation/Persistence/src/EntityFramework/SchemaFinalization/EfSchemaFinalizationGatesExtensions.cs",
        "foundation/Persistence/src/EntityFramework/SchemaFinalization/EfSchemaFinalizationOptions.cs",
        "foundation/Persistence/src/EntityFramework/SchemaFinalization/EfSchemaFinalizationRows.cs",
        "foundation/Persistence/src/EntityFramework/SchemaFinalization/EfSchemaFinalizationStore.cs",
        "foundation/Persistence/src/EntityFramework/SchemaFinalization/EfSchemaModuleFamilies.cs",
        "foundation/Persistence/src/EntityFramework/SchemaFinalization/EfSchemaModuleGate.cs",
        "foundation/Persistence/src/EntityFramework/SchemaFinalization/EfSchemaWriteGateInterceptor.cs",
        "foundation/Persistence/src/EntityFramework/SchemaFinalization/IEfSchemaBackfillStatusSource.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfCandidateEnvironmentInputsAttribute.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfCandidateEnvironmentInspectionContract.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfCandidateEnvironmentInspectionOperation.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfCandidateInspectionContract.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfCandidateInspectionOperation.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfMigrationPlan.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfModuleOrder.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfMySqlIdempotentScript.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfPersistenceParticipantCatalog.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfPersistenceResourceValidator.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfPostgreSqlScript.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfProviderAgreement.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfSqlServerScript.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfToolingConfigurationContext.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfToolingContextContract.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfToolingContextOperation.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfToolingContract.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfToolingExitCode.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfToolingFleet.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfToolingHost.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfToolingShellDefaultsAttribute.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfToolingShellDefaultsDeclaration.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/EfToolingTargetSelection.cs",
        "foundation/Persistence/src/EntityFramework/Tooling/IEfToolingShellDefaults.cs",
        "foundation/Persistence/src/EntityFramework/UnicodeOrdinalCasingTable.Generated.cs",
        "foundation/Persistence/src/EntityFramework/UnicodeOrdinalCasingTable.cs",
        "foundation/Persistence/src/EntityFramework/UsesEfModuleAttribute.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/AssemblyInfo.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Configuration/SecretRecordConfiguration.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/DependencyInjection/SecretsEntityFrameworkCoreRegistration.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Entities/SecretRecord.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/MySql/20260915205200_Initial.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/MySql/20260915205200_Initial.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/MySql/20260918232200_OrdinalCollation.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/MySql/20260918232200_OrdinalCollation.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/MySql/20260928002150_SchemaVersionStamp.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/MySql/20260928002150_SchemaVersionStamp.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/MySql/20260928040738_SchemaFinalization.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/MySql/20260928040738_SchemaFinalization.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/MySql/20261020202445_FreeNameOnDelete.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/MySql/20261020202445_FreeNameOnDelete.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/MySql/SecretsMySqlDbContextModelSnapshot.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/PostgreSql/20260910210216_Initial.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/PostgreSql/20260910210216_Initial.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/PostgreSql/20260911011058_WidenLookupKeys.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/PostgreSql/20260911011058_WidenLookupKeys.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/PostgreSql/20260918221655_OrdinalCollation.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/PostgreSql/20260918221655_OrdinalCollation.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/PostgreSql/20260928002110_SchemaVersionStamp.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/PostgreSql/20260928002110_SchemaVersionStamp.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/PostgreSql/20260928040734_SchemaFinalization.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/PostgreSql/20260928040734_SchemaFinalization.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/PostgreSql/20261020202251_FreeNameOnDelete.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/PostgreSql/20261020202251_FreeNameOnDelete.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/PostgreSql/SecretsPostgreSqlDbContextModelSnapshot.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/SqlServer/20260910210213_Initial.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/SqlServer/20260910210213_Initial.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/SqlServer/20260911010804_WidenLookupKeys.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/SqlServer/20260911010804_WidenLookupKeys.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/SqlServer/20260918221616_OrdinalCollation.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/SqlServer/20260918221616_OrdinalCollation.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/SqlServer/20260928002031_SchemaVersionStamp.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/SqlServer/20260928002031_SchemaVersionStamp.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/SqlServer/20260928040730_SchemaFinalization.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/SqlServer/20260928040730_SchemaFinalization.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/SqlServer/20261020202043_FreeNameOnDelete.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/SqlServer/20261020202043_FreeNameOnDelete.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/SqlServer/SecretsSqlServerDbContextModelSnapshot.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/Sqlite/20260910210210_Initial.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/Sqlite/20260910210210_Initial.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/Sqlite/20260911010717_WidenLookupKeys.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/Sqlite/20260911010717_WidenLookupKeys.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/Sqlite/20260928002001_SchemaVersionStamp.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/Sqlite/20260928002001_SchemaVersionStamp.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/Sqlite/20260928040726_SchemaFinalization.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/Sqlite/20260928040726_SchemaFinalization.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/Sqlite/20261020201900_FreeNameOnDelete.Designer.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/Sqlite/20261020201900_FreeNameOnDelete.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Migrations/Sqlite/SecretsSqliteDbContextModelSnapshot.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/SecretsDbContext.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/SecretsEfModule.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/SecretsEntityFrameworkCoreFeature.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/SecretsMySqlDbContext.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/SecretsPostgreSqlDbContext.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/SecretsSqlServerDbContext.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/SecretsSqliteDbContext.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Serialization/SecretsEfJson.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Stores/EfSecretRepository.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Stores/SecretDocument.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Stores/SecretRevisionMapper.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Stores/SecretsProjectionContract.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Stores/SecretsProjectionException.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Stores/SecretsProjectionReindex.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Stores/SecretsSearchKeys.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Stores/SecretsUnicodeOrdinalIgnoreCaseV1.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Stores/SecretsV1Upcaster.cs",
        "modules/Secrets/src/Persistence/EntityFrameworkCore/Stores/SecretsWriteVersion.cs",
        "foundation/Persistence/tests/EntityFramework/BindingDriftTests/EfRelationalProviderBindingDriftTests.Reuse.cs",
        "foundation/Persistence/tests/EntityFramework/BindingDriftTests/EfRelationalProviderBindingDriftTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/BackfillScenario.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/BackfillWithdrawalRace.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/CommandCaptureInterceptor.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/ConfigurationServices.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/ContractingModule.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/ContractingPairModule.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/ContractingSeedScenarios.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/DiagnosticsPersistenceBindingTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfConnectionDefaultsTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfContractingMigrationRefusalTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfDatabaseMigratorTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfHostConfigurationReaderTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfHostProviderTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfMigrateOptionsTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfMigrationsHistoryTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfOrdinalCollationTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfPayloadCodecTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfPayloadColumnsTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfPayloadCompressionSettingsTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfPersistenceCommandTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfPostMigrationActionsTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfPostgresConnectionDefaultsTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfProviderBindingValidatorTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfProviderGuardTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfRelationalExceptionClassifierTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfRelationalIdentityTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfRelationalModelInitializationTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfRelationalProviderBindingTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfSchemaBackfillOptionsTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfSchemaBackfillTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfSchemaChainStoreTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfSchemaChainTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfSchemaFamilyCatalogAcrossAssembliesTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfSchemaFinalizationInterleavingTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfSchemaFinalizationStoreTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfSchemaFinalizationTestFilter.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfSchemaFinalizationTestSupport.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfSchemaModuleGateTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfSchemaTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfSchemaUpcasterFixtureSupport.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfSchemaVersionMaterializationInterceptorTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfSchemaVersionSkewTestSupport.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfSchemaVersionTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfSchemaWriteGateInterceptorTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfSchemaWriteRefusedExceptionTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfSqliteSerialOpenInterceptorTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfSqliteSerialOpenStressTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfToolingConfigurationContextTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfToolingIncompatibleStoreTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfToolingTargetSelectionTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/EfWriteRetryTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/FakeFleet.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/FinalizationInsert.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/MigrateElsaTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/MigrationsAssemblyAssert.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/PersistenceConfigurationAdapterTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/PersistenceResolutionEvidenceTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/PersistenceResourceResolverTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/PersistenceResourceValidationTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/ProviderFailures.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/SchemaChains.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/SchemaGateSupport.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/SharedPersistenceLayoutTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/SourceRevisionSchemaFamilyTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/SourceRevisionTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/SqliteMigrationLockRow.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/StartupInsertRace.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/SyntheticOrders.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/TemporarySqliteDatabase.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/TemporarySqliteDatabaseTests.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/UnorderedRowLimitGuard.cs",
        "foundation/Persistence/tests/EntityFramework/Tests/UnorderedRowLimitGuardTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/MySql/Tests/MySqlContainerFixture.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/MySql/Tests/MySqlEfSecretRepositoryTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/PostgreSql/PackageFeedProbe/Program.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/PostgreSql/Tests/PostgreSqlEfSecretRepositoryTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/PostgreSql/Tests/PostgreSqlSecretsShellJourneyTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/PostgreSql/Tests/PostgresContainerFixture.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/PostgreSql/Tests/SecretsPackageFeedProbeTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/PostgreSql/Tests/Support/SecretsPackageFeedProbeRunner.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/SqlServer/Tests/SqlServerContainerFixture.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/SqlServer/Tests/SqlServerEfSecretRepositoryTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SecretsEfMigrationGeneratorTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SecretsEfModuleMigrationTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SecretsEntityFrameworkCoreFeatureTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SecretsEntityFrameworkCoreShellReloadTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SecretsFeatureKeySettingsShellTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SecretsHostCatalog.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SecretsNameSchemaTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SecretsPersistenceCompositionTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SecretsPersistenceHostJourneyTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SecretsProjectionContractTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SecretsProjectionReindexTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SecretsSearchKeysTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SqliteEfSecretRepositoryContractTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/SqliteEfSecretRepositoryTests.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/Support/PersistenceCliProcessRunner.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/Support/PreReuseSecretsModel.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/Support/PreStampSecretsModel.cs",
        "modules/Secrets/tests/Persistence/EntityFrameworkCore/Tests/Support/SecretNameReuseScenario.cs",
    ];

    [Fact]
    public void Pilot_paths_and_projects_are_the_reviewed_adr_0072_allowlist()
    {
        Assert.Equal(
            [
                "foundation/Persistence/src/EntityFramework/",
                "modules/Secrets/src/Persistence/EntityFrameworkCore/",
                "foundation/Persistence/tests/EntityFramework/",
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
        var policy = PackageIncludes(RepoPath("foundation", "Persistence", "src", "EntityFramework", "Elsa.Persistence.EntityFramework.csproj"));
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
            .Where(path => !IsBuildOutput(path))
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
