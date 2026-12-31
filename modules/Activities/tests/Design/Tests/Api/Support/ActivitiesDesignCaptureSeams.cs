using Elsa.Activities.Design.Api;
using Elsa.Activities.Design.Api.Commands;
using Elsa.Activities.Design.Api.Models;
using Elsa.Api.Compatibility.Testing.Manifests;
using Elsa.Foundation.Identity.Core.Authentication;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Mediator.Core.Contracts;
using Elsa.Primitives.Exceptions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Collections;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Elsa.Activities.Design.Tests.Api.Support;

internal sealed class CaptureAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ActivitiesDesignBeforeCapture";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var identity = Request.Headers[ActivitiesDesignCompatibilityCases.IdentityHeader].ToString();
        if (string.IsNullOrWhiteSpace(identity))
            return Task.FromResult(AuthenticateResult.NoResult());

        var claims = new ClaimsIdentity(Scheme.Name);
        claims.AddClaim(new Claim(IdentityClaimTypes.Normalized, "v1"));
        claims.AddClaim(new Claim(IdentityClaimTypes.Permission, PermissionKey.Wildcard));
        claims.AddClaim(new Claim(IdentityClaimTypes.TenantId, "capture-tenant"));
        claims.AddClaim(new Claim(ClaimTypes.NameIdentifier, "capture-actor"));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(claims), Scheme.Name)));
    }
}

internal static class CaptureResponseFactory
{
    private static readonly DateTimeOffset FixedTime = new(2026, 8, 17, 12, 0, 0, TimeSpan.Zero);

    public static object Create(Type type) => Create(type, 0) ?? throw new InvalidOperationException($"Cannot create capture response '{type.FullName}'.");

    private static object? Create(Type type, int depth)
    {
        if (depth > 8)
            return null;
        if (type == typeof(string))
            return "capture";
        if (type == typeof(DateTimeOffset))
            return FixedTime;
        if (type == typeof(DateTime))
            return FixedTime.UtcDateTime;
        if (type == typeof(JsonElement))
        {
            using var document = JsonDocument.Parse("{}");
            return document.RootElement.Clone();
        }
        if (type == typeof(CancellationToken))
            return CancellationToken.None;
        if (type == typeof(Guid))
            return Guid.Parse("00000000-0000-0000-0000-000000000001");
        if (type.IsEnum)
            return Enum.GetValues(type).GetValue(0);
        if (Nullable.GetUnderlyingType(type) is not null)
            return null;
        if (type.IsArray)
            return Array.CreateInstance(type.GetElementType()!, 0);
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>))
            return Activator.CreateInstance(type);
        if (type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type))
        {
            var elementType = type.GetGenericArguments().SingleOrDefault();
            if (elementType is not null)
                return Array.CreateInstance(elementType, 0);
        }
        if (type == typeof(object) || type.IsInterface || type.IsAbstract)
            return null;
        if (type.IsValueType)
            return Activator.CreateInstance(type);

        var constructor = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .OrderBy(candidate => candidate.GetParameters().Length)
            .FirstOrDefault();
        if (constructor is null)
            return Activator.CreateInstance(type);

        var arguments = constructor.GetParameters()
            .Select(parameter => CreateParameter(parameter.ParameterType, depth + 1))
            .ToArray();
        return constructor.Invoke(arguments);
    }

    private static object? CreateParameter(Type type, int depth)
    {
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>))
        {
            var arguments = type.GetGenericArguments();
            return Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(arguments));
        }

        return Create(type, depth);
    }
}
