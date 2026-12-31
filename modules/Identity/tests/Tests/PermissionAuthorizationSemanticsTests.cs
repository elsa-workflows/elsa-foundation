using System.Security.Claims;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Foundation.Identity.Tests;

public sealed class PermissionAuthorizationSemanticsTests
{
    [Fact]
    public void A_handler_without_a_visibility_declaration_may_restrict_individual_items()
    {
        IPermissionResourceHandler handler = new ConditionalGrantResourceHandler();

        Assert.True(handler.MayRestrictIndividualResources("orders:read"));
    }

    [Fact]
    public async Task AnyAndAllEvaluateCanonicalMembersInOrderAndShortCircuit()
    {
        var state = new EvaluationState();
        state.Results["ORDERS:READ"] = false;
        state.Results["ORDERS:WRITE"] = true;
        using var provider = BuildProvider(state);
        var authorization = provider.GetRequiredService<IAuthorizationService>();
        var codec = provider.GetRequiredService<IPermissionPolicyCodec>();

        var any = await authorization.AuthorizeAsync(TrustedPrincipal(), null,
            codec.Format(PermissionPolicyDescriptor.Any("orders:write", "orders:read", "ORDERS:READ")));
        Assert.True(any.Succeeded);
        Assert.Equal(["ORDERS:READ", "ORDERS:WRITE"], state.EvaluatorCalls);

        state.Reset();
        state.Results["ORDERS:READ"] = true;
        var anyShortCircuit = await authorization.AuthorizeAsync(TrustedPrincipal(), null,
            codec.Format(PermissionPolicyDescriptor.Any("orders:write", "orders:read")));
        Assert.True(anyShortCircuit.Succeeded);
        Assert.Equal(["ORDERS:READ"], state.EvaluatorCalls);

        state.Reset();
        state.Results["ORDERS:READ"] = true;
        state.Results["ORDERS:WRITE"] = false;
        var all = await authorization.AuthorizeAsync(TrustedPrincipal(), null,
            codec.Format(PermissionPolicyDescriptor.All("orders:write", "orders:read")));
        Assert.False(all.Succeeded);
        Assert.Equal(["ORDERS:READ", "ORDERS:WRITE"], state.EvaluatorCalls);

        state.Reset();
        state.Results["ORDERS:READ"] = false;
        var allShortCircuit = await authorization.AuthorizeAsync(TrustedPrincipal(), null,
            codec.Format(PermissionPolicyDescriptor.All("orders:write", "orders:read")));
        Assert.False(allShortCircuit.Succeeded);
        Assert.Equal(["ORDERS:READ"], state.EvaluatorCalls);
    }

    [Fact]
    public async Task ResourceDenialVetoesGrantAndEvaluatorWhileAnyMembersRemainIsolated()
    {
        var state = new EvaluationState();
        using var provider = BuildProvider(state, services =>
        {
            services.AddScoped<IPermissionResourceHandler, ConditionalGrantResourceHandler>();
            services.AddScoped<IPermissionResourceHandler, ConditionalDenyResourceHandler>();
        });
        var authorization = provider.GetRequiredService<IAuthorizationService>();
        var codec = provider.GetRequiredService<IPermissionPolicyCodec>();

        var deniedSingle = await authorization.AuthorizeAsync(TrustedPrincipal(), new DomainResource("tenant-a"),
            codec.Format(PermissionPolicyDescriptor.Single("orders:read")));
        Assert.False(deniedSingle.Succeeded);
        Assert.Empty(state.EvaluatorCalls);

        var any = await authorization.AuthorizeAsync(TrustedPrincipal(), new DomainResource("tenant-a"),
            codec.Format(PermissionPolicyDescriptor.Any("orders:read", "orders:write")));
        Assert.True(any.Succeeded);
        Assert.Empty(state.EvaluatorCalls);

        var all = await authorization.AuthorizeAsync(TrustedPrincipal(), new DomainResource("tenant-a"),
            codec.Format(PermissionPolicyDescriptor.All("orders:read", "orders:write")));
        Assert.False(all.Succeeded);
        Assert.Empty(state.EvaluatorCalls);
    }

    [Fact]
    public async Task OperationalFailuresPropagateAndStopLaterGrantSources()
    {
        var state = new EvaluationState();
        using (var provider = BuildProvider(state, services =>
               {
                   services.AddScoped<IPermissionResourceHandler, ThrowingResourceHandler>();
                   services.AddScoped<IPermissionResourceHandler, LaterGrantResourceHandler>();
               }))
        {
            var authorization = provider.GetRequiredService<IAuthorizationService>();
            var policy = provider.GetRequiredService<IPermissionPolicyCodec>()
                .Format(PermissionPolicyDescriptor.Single("orders:read"));

            await Assert.ThrowsAsync<TimeoutException>(() => authorization.AuthorizeAsync(TrustedPrincipal(), null, policy));
            Assert.Equal(0, state.LaterResourceCalls);
            Assert.Empty(state.EvaluatorCalls);
        }

        state.Reset();
        state.EvaluatorException = new InvalidOperationException("evaluator failed");
        using (var provider = BuildProvider(state))
        {
            var authorization = provider.GetRequiredService<IAuthorizationService>();
            var policy = provider.GetRequiredService<IPermissionPolicyCodec>()
                .Format(PermissionPolicyDescriptor.Single("orders:read"));

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => authorization.AuthorizeAsync(TrustedPrincipal(), null, policy));
            Assert.Equal("evaluator failed", exception.Message);
            Assert.Equal(["ORDERS:READ"], state.EvaluatorCalls);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_explicit_HTTP_resource_supplies_its_own_cancellation_token(bool hasAmbientRequest)
    {
        var state = new EvaluationState();
        using var provider = BuildProvider(state, services =>
            services.AddScoped<IPermissionResourceHandler, CancellationRecordingResourceHandler>());
        using var source = new CancellationTokenSource();
        var resource = new DefaultHttpContext { RequestServices = provider, RequestAborted = source.Token };
        var ambient = hasAmbientRequest
            ? new DefaultHttpContext { RequestAborted = new CancellationToken(canceled: true) }
            : null;

        await AssertResourceCancellationAsync(provider, state, resource, ambient, source.Token);
    }

    [Fact]
    public async Task A_domain_resource_keeps_its_tenant_without_retaining_a_previous_request_token()
    {
        var state = new EvaluationState();
        using var provider = BuildProvider(state, services =>
            services.AddScoped<IPermissionResourceHandler, CancellationRecordingResourceHandler>());
        using var source = new CancellationTokenSource();
        var request = new DefaultHttpContext { RequestAborted = source.Token };
        var resource = new DomainResource("tenant-resource");

        await AssertResourceCancellationAsync(provider, state, resource, request, source.Token);
        Assert.Equal("tenant-resource", Assert.Single(state.TenantIds));

        state.Reset();
        await AssertResourceCancellationAsync(provider, state, resource, null, CancellationToken.None);
    }

    [Fact]
    public async Task CancellationIsEnforcedBeforeAndAfterReplacementSourcesThatIgnoreTheToken()
    {
        var state = new EvaluationState();
        using var provider = BuildProvider(state, services =>
        {
            services.AddScoped<IPermissionResourceHandler, CancellationRecordingResourceHandler>();
            services.AddScoped<IPermissionResourceHandler, LaterGrantResourceHandler>();
        });
        var authorization = provider.GetRequiredService<IAuthorizationService>();
        var policy = provider.GetRequiredService<IPermissionPolicyCodec>()
            .Format(PermissionPolicyDescriptor.Single("orders:read"));

        using (var alreadyCancelled = new CancellationTokenSource())
        {
            alreadyCancelled.Cancel();
            var context = new DefaultHttpContext { RequestAborted = alreadyCancelled.Token };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => authorization.AuthorizeAsync(TrustedPrincipal(), context, policy));

            Assert.Empty(state.Resources);
            Assert.Equal(0, state.LaterResourceCalls);
            Assert.Empty(state.EvaluatorCalls);
        }

        state.Reset();
        using (var cancelledByResource = new CancellationTokenSource())
        {
            state.ResourceCallback = cancelledByResource.Cancel;
            var context = new DefaultHttpContext { RequestAborted = cancelledByResource.Token };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => authorization.AuthorizeAsync(TrustedPrincipal(), context, policy));

            Assert.Single(state.Resources);
            Assert.Equal(0, state.LaterResourceCalls);
            Assert.Empty(state.EvaluatorCalls);
        }

        state.Reset();
        state.Results["ORDERS:READ"] = true;
        using var evaluatorProvider = BuildProvider(state);
        var evaluatorAuthorization = evaluatorProvider.GetRequiredService<IAuthorizationService>();
        using (var cancelledByEvaluator = new CancellationTokenSource())
        {
            state.EvaluatorCallback = cancelledByEvaluator.Cancel;
            var context = new DefaultHttpContext { RequestAborted = cancelledByEvaluator.Token };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => evaluatorAuthorization.AuthorizeAsync(TrustedPrincipal(), context, policy));

            Assert.Equal(["ORDERS:READ"], state.EvaluatorCalls);
        }
    }

    [Fact]
    public async Task Cancelling_the_caller_interrupts_the_resource_handler()
    {
        var probe = new CancellationProbe();
        using var provider = BuildProvider(new(), services =>
        {
            services.AddSingleton(probe);
            services.AddScoped<IPermissionResourceHandler, DelayedResourceHandler>();
        });
        var authorization = provider.GetRequiredService<IPermissionAuthorizationService>();
        using var caller = new CancellationTokenSource();
        var operation = authorization.AuthorizeAsync(
            new PermissionEvaluationContext(TrustedPrincipal(), "orders:read"), caller.Token).AsTask();

        var observed = await probe.WaitUntilStartedAsync();
        caller.Cancel();

        Assert.Equal((caller.Token, caller.Token), observed);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
    }

    [Fact]
    public async Task Permission_context_cancellation_is_forwarded_when_it_is_the_only_token()
    {
        var state = new EvaluationState();
        state.Results["orders:read"] = true;
        using var provider = BuildProvider(state);
        var authorization = provider.GetRequiredService<IPermissionAuthorizationService>();
        using var contextCancellation = new CancellationTokenSource();

        var result = await authorization.AuthorizeAsync(
            new PermissionEvaluationContext(TrustedPrincipal(), "orders:read")
            {
                CancellationToken = contextCancellation.Token
            });

        Assert.True(result.Succeeded);
        Assert.Equal((contextCancellation.Token, contextCancellation.Token), Assert.Single(state.Tokens));
    }

    public enum CancellationSource
    {
        Caller,
        EvaluationContext,
        HttpRequest
    }

    [Theory]
    [InlineData(CancellationSource.Caller)]
    [InlineData(CancellationSource.EvaluationContext)]
    [InlineData(CancellationSource.HttpRequest)]
    public async Task Each_source_can_interrupt_an_in_flight_permission_evaluation(CancellationSource source)
    {
        var probe = new CancellationProbe();
        var services = CreateServices();
        services.AddSingleton(probe);
        services.ReplacePermissionEvaluator<BlockingPermissionEvaluator>();
        using var provider = services.BuildServiceProvider();
        var authorization = provider.GetRequiredService<IPermissionAuthorizationService>();
        var accessor = provider.GetRequiredService<IHttpContextAccessor>();
        using var caller = new CancellationTokenSource();
        using var evaluation = new CancellationTokenSource();
        using var request = new CancellationTokenSource();
        var selected = source switch
        {
            CancellationSource.Caller => caller,
            CancellationSource.EvaluationContext => evaluation,
            CancellationSource.HttpRequest => request,
            _ => throw new ArgumentOutOfRangeException(nameof(source))
        };
        accessor.HttpContext = new DefaultHttpContext { RequestAborted = request.Token };
        try
        {
            var context = new PermissionEvaluationContext(TrustedPrincipal(), "orders:read")
            {
                CancellationToken = evaluation.Token
            };
            var operation = authorization.AuthorizeAsync(context, caller.Token).AsTask();

            var (linkedToken, contextToken) = await probe.WaitUntilStartedAsync();
            Assert.Equal(linkedToken, contextToken);
            Assert.NotEqual(caller.Token, linkedToken);
            Assert.NotEqual(evaluation.Token, linkedToken);
            Assert.NotEqual(request.Token, linkedToken);
            Assert.False(linkedToken.IsCancellationRequested);

            selected.Cancel();

            Assert.True(linkedToken.IsCancellationRequested, $"Cancelling {source} did not reach the evaluator.");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }

    private static async Task AssertResourceCancellationAsync(
        IServiceProvider provider,
        EvaluationState state,
        object resource,
        HttpContext? ambientRequest,
        CancellationToken expected)
    {
        var authorization = provider.GetRequiredService<IAuthorizationService>();
        var policy = provider.GetRequiredService<IPermissionPolicyCodec>()
            .Format(PermissionPolicyDescriptor.Single("orders:read"));
        var accessor = provider.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = ambientRequest;
        try
        {
            var result = await authorization.AuthorizeAsync(TrustedPrincipal(), resource, policy);

            Assert.True(result.Succeeded);
            Assert.Same(resource, Assert.Single(state.Resources));
            Assert.Equal((expected, expected), Assert.Single(state.Tokens));
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }

    private static ServiceCollection CreateServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFoundationIdentityAbstractions(options =>
            options.NormalizedAuthenticationTypes = new HashSet<string>(StringComparer.Ordinal) { "trusted" });
        return services;
    }

    private static ServiceProvider BuildProvider(EvaluationState state, Action<IServiceCollection>? configure = null)
    {
        var services = CreateServices();
        services.AddSingleton(state);
        services.ReplacePermissionEvaluator<RecordingPermissionEvaluator>();
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private static ClaimsPrincipal TrustedPrincipal() => new(new ClaimsIdentity(
    [
        new Claim(IdentityClaimTypes.Normalized, "v1"),
        new Claim(IdentityClaimTypes.TenantId, "tenant-claim")
    ], "trusted"));

    private sealed record DomainResource(string TenantId);

    private sealed class EvaluationState
    {
        public Dictionary<string, bool> Results { get; } = new(StringComparer.Ordinal);
        public List<string> EvaluatorCalls { get; } = [];
        public List<object?> Resources { get; } = [];
        public List<(CancellationToken Argument, CancellationToken Context)> Tokens { get; } = [];
        public List<string?> TenantIds { get; } = [];
        public Exception? EvaluatorException { get; set; }
        public int LaterResourceCalls { get; set; }
        public Action? ResourceCallback { get; set; }
        public Action? EvaluatorCallback { get; set; }

        public void Reset()
        {
            Results.Clear();
            EvaluatorCalls.Clear();
            Resources.Clear();
            Tokens.Clear();
            TenantIds.Clear();
            EvaluatorException = null;
            LaterResourceCalls = 0;
            ResourceCallback = null;
            EvaluatorCallback = null;
        }
    }

    private sealed class RecordingPermissionEvaluator(EvaluationState state) : IPermissionEvaluator
    {
        public ValueTask<PermissionEvaluationResult> EvaluateAsync(
            PermissionEvaluationContext context,
            CancellationToken cancellationToken = default)
        {
            state.EvaluatorCalls.Add(context.Permission);
            state.Tokens.Add((cancellationToken, context.CancellationToken));
            state.EvaluatorCallback?.Invoke();
            if (state.EvaluatorException is not null)
                throw state.EvaluatorException;

            return ValueTask.FromResult(state.Results.GetValueOrDefault(context.Permission)
                ? PermissionEvaluationResult.Success
                : PermissionEvaluationResult.Denied());
        }
    }

    private sealed class ConditionalGrantResourceHandler : IPermissionResourceHandler
    {
        public ValueTask<PermissionEvaluationResult?> EvaluateAsync(
            PermissionEvaluationContext context,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<PermissionEvaluationResult?>(PermissionEvaluationResult.Success);
    }

    private sealed class ConditionalDenyResourceHandler : IPermissionResourceHandler
    {
        public ValueTask<PermissionEvaluationResult?> EvaluateAsync(
            PermissionEvaluationContext context,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<PermissionEvaluationResult?>(context.Permission == "ORDERS:READ"
                ? PermissionEvaluationResult.Denied()
                : null);
    }

    private sealed class ThrowingResourceHandler : IPermissionResourceHandler
    {
        public ValueTask<PermissionEvaluationResult?> EvaluateAsync(
            PermissionEvaluationContext context,
            CancellationToken cancellationToken = default) =>
            throw new TimeoutException("resource timed out");
    }

    private sealed class LaterGrantResourceHandler(EvaluationState state) : IPermissionResourceHandler
    {
        public ValueTask<PermissionEvaluationResult?> EvaluateAsync(
            PermissionEvaluationContext context,
            CancellationToken cancellationToken = default)
        {
            state.LaterResourceCalls++;
            return ValueTask.FromResult<PermissionEvaluationResult?>(PermissionEvaluationResult.Success);
        }
    }

    private sealed class CancellationRecordingResourceHandler(EvaluationState state) : IPermissionResourceHandler
    {
        public ValueTask<PermissionEvaluationResult?> EvaluateAsync(
            PermissionEvaluationContext context,
            CancellationToken cancellationToken = default)
        {
            state.Resources.Add(context.Resource);
            state.Tokens.Add((cancellationToken, context.CancellationToken));
            state.TenantIds.Add(context.TenantId);
            state.ResourceCallback?.Invoke();

            return ValueTask.FromResult<PermissionEvaluationResult?>(PermissionEvaluationResult.Success);
        }
    }

    private sealed class CancellationProbe
    {
        private readonly TaskCompletionSource<(CancellationToken Argument, CancellationToken Context)> _started =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<(CancellationToken Argument, CancellationToken Context)> WaitUntilStartedAsync() =>
            _started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        public Task WaitForCancellationAsync(PermissionEvaluationContext context, CancellationToken cancellationToken)
        {
            _started.SetResult((cancellationToken, context.CancellationToken));
            return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private sealed class BlockingPermissionEvaluator(CancellationProbe probe) : IPermissionEvaluator
    {
        public async ValueTask<PermissionEvaluationResult> EvaluateAsync(
            PermissionEvaluationContext context,
            CancellationToken cancellationToken = default)
        {
            await probe.WaitForCancellationAsync(context, cancellationToken);
            return PermissionEvaluationResult.Success;
        }
    }

    private sealed class DelayedResourceHandler(CancellationProbe probe) : IPermissionResourceHandler
    {
        public async ValueTask<PermissionEvaluationResult?> EvaluateAsync(
            PermissionEvaluationContext context,
            CancellationToken cancellationToken = default)
        {
            await probe.WaitForCancellationAsync(context, cancellationToken);
            return null;
        }
    }
}
