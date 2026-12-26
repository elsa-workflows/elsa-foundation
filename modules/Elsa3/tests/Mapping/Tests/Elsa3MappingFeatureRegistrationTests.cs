using CShells.Lifecycle;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.ActivityMap;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Exceptions;
using Elsa3.Mapping.Internal;
using Elsa3.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// Framework §2.6.2: the mapping's replacement contracts (<see cref="IElsa3DefinitionConverter"/>,
/// <see cref="IElsa3NodeConverter"/>, <see cref="IElsa3ActivityMap"/>) are registered with TryAdd, a host's own
/// registration wins, and composing a second one, or replacing only one of the two converters, fails shell activation.
/// </summary>
public sealed class Elsa3MappingFeatureRegistrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_converter_feature_binds_its_engineer_null_policy_option(bool apply)
    {
        var services = new ServiceCollection();
        new Elsa3MappingFeature { ApplyElsa3NullPolicies = apply }.ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        Assert.Equal(apply, provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<Elsa3MappingOptions>>().Value.ApplyElsa3NullPolicies);
        Assert.True(new Elsa3MappingOptions().ApplyElsa3NullPolicies);
    }

    // Spec 1245 T010: every node-rewrite kind a map entry names has exactly one registered strategy, ExecuteWorkflowAsDispatch
    // included.
    [Fact]
    public void Every_node_rewrite_kind_has_one_registered_strategy()
    {
        var services = new ServiceCollection();
        new Elsa3MappingFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();

        var kinds = provider.GetServices<Elsa3.Mapping.ActivityMap.Rewrites.IElsa3NodeRewrite>().Select(rewrite => rewrite.Kind).ToArray();

        Assert.Equal(Enum.GetValues<Elsa3NodeRewriteKind>().Order(), kinds.Order());
    }

    // #6242: the materializer also analyses the items an apply left out for a refused reusable.
    [Fact]
    public void The_materializer_is_registered_as_the_blocked_item_analyzer()
    {
        var services = new ServiceCollection();
        new Elsa3MappingFeature().ConfigureServices(services);

        var descriptor = Assert.Single(services, service => service.ServiceType == typeof(Elsa3.Activities.Design.Import.Contracts.IReusableActivityImportBlockedItemAnalyzer));
        Assert.Equal(typeof(Elsa3.Mapping.Services.Elsa3ReusableActivityImportMaterializer), descriptor.ImplementationType);
        Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
    }

    // Spec 1223 FR-034: a date interpretation the converter cannot apply fails composition, naming the fix.
    [Theory]
    [InlineData(Elsa3DateInterpretation.SourceTimeZone, null, "no source time zone")]
    [InlineData(Elsa3DateInterpretation.SourceTimeZone, "Central European Standard Time", "not an IANA time zone ID")]
    [InlineData(Elsa3DateInterpretation.SourceTimeZone, "Mars/Olympus", "not an IANA time zone ID")]
    [InlineData(Elsa3DateInterpretation.AssumeUtc, "Europe/Amsterdam", "Set the date interpretation to SourceTimeZone")]
    public void A_date_interpretation_that_cannot_be_applied_fails_composition(
        Elsa3DateInterpretation interpretation, string? zone, string guidance)
    {
        var feature = new Elsa3MappingFeature { DateInterpretation = interpretation, SourceTimeZone = zone };

        var exception = Assert.Throws<InvalidOperationException>(() => feature.ConfigureServices(new ServiceCollection()));

        Assert.Contains(guidance, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_source_time_zone_is_composed_into_the_converter_options()
    {
        var services = new ServiceCollection();
        new Elsa3MappingFeature { DateInterpretation = Elsa3DateInterpretation.SourceTimeZone, SourceTimeZone = "Europe/Amsterdam" }
            .ConfigureServices(services);
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<Elsa3ConversionOptions>>().Value;
        Assert.Equal(Elsa3DateInterpretation.SourceTimeZone, options.DateInterpretation);
        Assert.Equal("Europe/Amsterdam", options.SourceTimeZone);
    }

    // #6341: a time-out Elsa 4's SendHttpRequest would not accept fails composition, not a run.
    [Theory]
    [InlineData("00:00:00")]
    [InlineData("-00:00:01")]
    [InlineData("1.00:00:01")]
    public void A_source_HTTP_timeout_Elsa_4_does_not_accept_fails_composition(string timeout)
    {
        var feature = new Elsa3MappingFeature { SourceHttpTimeout = TimeSpan.Parse(timeout, System.Globalization.CultureInfo.InvariantCulture) };

        var exception = Assert.Throws<InvalidOperationException>(() => feature.ConfigureServices(new ServiceCollection()));

        Assert.Contains("source HTTP timeout", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_converter_registered_first_wins_and_also_converts_nodes()
    {
        var host = new HostConverter();
        var services = new ServiceCollection();
        services.AddScoped<IElsa3DefinitionConverter>(_ => host);

        new Elsa3MappingFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        Assert.Same(host, scope.ServiceProvider.GetRequiredService<IElsa3DefinitionConverter>());
        Assert.Same(host, scope.ServiceProvider.GetRequiredService<IElsa3NodeConverter>());
        await CheckAsync(services);
    }

    [Fact]
    public async Task A_host_definition_converter_that_cannot_convert_nodes_is_reported_when_a_node_converter_is_resolved()
    {
        // A factory registration hides its type from the composition check, so the refusal comes at resolution.
        var services = new ServiceCollection();
        services.AddScoped<IElsa3DefinitionConverter>(_ => new DefinitionOnlyConverter());

        new Elsa3MappingFeature().ConfigureServices(services);
        await CheckAsync(services);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var refusal = Assert.Throws<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IElsa3NodeConverter>());
        Assert.Contains(nameof(IElsa3NodeConverter), refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_definition_converter_of_a_type_that_cannot_convert_nodes_fails_activation()
    {
        var services = new ServiceCollection();
        services.AddScoped<IElsa3DefinitionConverter, DefinitionOnlyConverter>();
        new Elsa3MappingFeature().ConfigureServices(services);

        var refusal = await Assert.ThrowsAsync<PartialElsa3ConverterReplacementException>(() => CheckAsync(services));

        Assert.Equal(typeof(IElsa3DefinitionConverter), refusal.Replaced);
        Assert.Equal(typeof(IElsa3NodeConverter), refusal.Missing);
        Assert.Equal($"'{typeof(DefinitionOnlyConverter).FullName}'", refusal.Implementation);
    }

    [Fact]
    public async Task A_host_node_converter_beside_the_default_definition_converter_fails_activation()
    {
        var services = new ServiceCollection();
        services.AddScoped<IElsa3NodeConverter, HostNodeConverter>();
        new Elsa3MappingFeature().ConfigureServices(services);

        var refusal = await Assert.ThrowsAsync<PartialElsa3ConverterReplacementException>(() => CheckAsync(services));

        Assert.Equal(typeof(IElsa3NodeConverter), refusal.Replaced);
        Assert.Equal(typeof(IElsa3DefinitionConverter), refusal.Missing);
    }

    [Fact]
    public async Task A_host_can_replace_both_converters_with_its_own_node_conversion_context()
    {
        var services = new ServiceCollection();
        services.AddScoped<IElsa3DefinitionConverter, DefinitionOnlyConverter>();
        services.AddScoped<IElsa3NodeConverter, HostNodeConverter>();
        new Elsa3MappingFeature().ConfigureServices(services);

        await CheckAsync(services);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var converter = scope.ServiceProvider.GetRequiredService<IElsa3NodeConverter>();
        var request = new Elsa3ConversionRequest(new Elsa3WorkflowDefinition { Root = new Elsa3Activity { Id = "root", Type = "Elsa.Flowchart" } });

        var prepared = await converter.PrepareAsync(request);

        Assert.IsType<HostNodeConverter>(converter);
        Assert.Same(request, Assert.IsType<HostNodeConversionContext>(prepared.Value).Request);
    }

    [Fact]
    public async Task The_feature_registers_the_composition_check_as_a_shell_initializer()
    {
        var services = new ServiceCollection();
        new Elsa3MappingFeature().ConfigureServices(services);
        services.AddSingleton<IElsa3ActivityMap, HostActivityMap>();

        await using var provider = services.BuildServiceProvider();
        var check = Assert.Single(provider.GetServices<IShellInitializer>(), initializer => initializer is Elsa3MappingCompositionCheck);
        await Assert.ThrowsAsync<MultipleElsa3MappingRegistrationsException>(() => check.InitializeAsync());
    }

    [Fact]
    public async Task A_second_activity_map_registered_after_the_feature_fails_activation_naming_both()
    {
        var services = new ServiceCollection();
        new Elsa3MappingFeature().ConfigureServices(services);
        services.AddSingleton<IElsa3ActivityMap, HostActivityMap>();

        var refusal = await Assert.ThrowsAsync<MultipleElsa3MappingRegistrationsException>(() => CheckAsync(services));

        Assert.Equal(typeof(IElsa3ActivityMap), refusal.Contract);
        Assert.Equal([$"'{typeof(Elsa3BuiltInActivityMap).FullName}'", $"'{typeof(HostActivityMap).FullName}'"], refusal.Implementations);
    }

    [Fact]
    public async Task Registering_the_feature_twice_composes_one_of_each_contract()
    {
        var services = new ServiceCollection();
        new Elsa3MappingFeature().ConfigureServices(services);
        new Elsa3MappingFeature().ConfigureServices(services);

        await CheckAsync(services);
        foreach (var contract in Elsa3MappingCompositionCheck.ReplacementContracts)
            Assert.Single(services, descriptor => descriptor.ServiceType == contract);
    }

    private static Task CheckAsync(IServiceCollection services) =>
        new Elsa3MappingCompositionCheck(new Elsa3MappingComposition(services)).InitializeAsync();

    private sealed class HostConverter : IElsa3DefinitionConverter, IElsa3NodeConverter
    {
        public ValueTask<Elsa3MigrationResult<Elsa3ConvertedDefinition>> ConvertAsync(Elsa3ConversionRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask<Elsa3MigrationResult<Elsa3NodeConversionContext>> PrepareAsync(Elsa3ConversionRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask<Elsa3MigrationResult<ActivityNode>> ConvertNodeAsync(Elsa3NodeConversionContext context, Elsa3Activity node, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class DefinitionOnlyConverter : IElsa3DefinitionConverter
    {
        public ValueTask<Elsa3MigrationResult<Elsa3ConvertedDefinition>> ConvertAsync(Elsa3ConversionRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class HostNodeConverter : IElsa3NodeConverter
    {
        public ValueTask<Elsa3MigrationResult<Elsa3NodeConversionContext>> PrepareAsync(Elsa3ConversionRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Elsa3MigrationResult<Elsa3NodeConversionContext>.Success(new HostNodeConversionContext(request), []));

        public ValueTask<Elsa3MigrationResult<ActivityNode>> ConvertNodeAsync(Elsa3NodeConversionContext context, Elsa3Activity node, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class HostNodeConversionContext(Elsa3ConversionRequest request) : Elsa3NodeConversionContext(request);

    private sealed class HostActivityMap : IElsa3ActivityMap
    {
        public IReadOnlyList<Elsa3ActivityMapEntry> Entries => [];

        public Elsa3ActivityMapEntry? Find(string elsa3TypeName) => null;
    }
}
