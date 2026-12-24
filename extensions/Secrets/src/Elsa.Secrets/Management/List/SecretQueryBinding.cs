using System.Globalization;
using Elsa.Secrets.Core;
using Microsoft.AspNetCore.Http;

namespace Elsa.Secrets.Management.List;

/// <summary>Reads a <see cref="SecretQuery"/> from the query string and names the first value that does not parse.</summary>
internal static class SecretQueryBinding
{
    public static bool TryBind(
        IQueryCollection values,
        out SecretQuery query,
        out QueryBindingError error)
    {
        var statusValue = Value(values, "status");
        if (statusValue is not null && !Enum.TryParse<SecretStatus>(statusValue, true, out _))
            return Invalid("status", statusValue, nameof(SecretStatus), out query, out error);

        var activeOnlyValue = Value(values, "activeOnly");
        if (activeOnlyValue is not null && !bool.TryParse(activeOnlyValue, out _))
            return Invalid("activeOnly", activeOnlyValue, nameof(Boolean), out query, out error);

        var pageValue = Value(values, "page");
        if (pageValue is not null && !int.TryParse(pageValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            return Invalid("page", pageValue, nameof(Int32), out query, out error);

        var pageSizeValue = Value(values, "pageSize");
        if (pageSizeValue is not null && !int.TryParse(pageSizeValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            return Invalid("pageSize", pageSizeValue, nameof(Int32), out query, out error);

        query = new SecretQuery
        {
            Search = Value(values, "search"),
            TypeName = Value(values, "typeName"),
            TypeNames = Values(values, "typeNames"),
            StoreName = Value(values, "storeName"),
            StoreNames = Values(values, "storeNames"),
            Scope = Value(values, "scope"),
            Status = statusValue is null ? null : Enum.Parse<SecretStatus>(statusValue, true),
            ActiveOnly = activeOnlyValue is not null && bool.Parse(activeOnlyValue),
            Page = pageValue is null ? null : int.Parse(pageValue, NumberStyles.Integer, CultureInfo.InvariantCulture),
            PageSize = pageSizeValue is null ? null : int.Parse(pageSizeValue, NumberStyles.Integer, CultureInfo.InvariantCulture)
        };
        error = default;
        return true;
    }

    private static bool Invalid(
        string name,
        string value,
        string typeName,
        out SecretQuery query,
        out QueryBindingError error)
    {
        query = new SecretQuery();
        error = new QueryBindingError(name, $"Value [{value}] is not valid for a [{typeName}] property!");
        return false;
    }

    public static IResult Problem(QueryBindingError error) =>
        SecretsHttp.Json(
            new InvalidSecretQuery(
                StatusCodes.Status400BadRequest,
                "One or more errors occurred!",
                new Dictionary<string, string[]>(StringComparer.Ordinal) { [error.Name] = [error.Reason] }),
            StatusCodes.Status400BadRequest,
            "application/problem+json");

    private static string? Value(IQueryCollection query, string key) =>
        query.TryGetValue(key, out var values) ? values.ToString() : null;

    private static ICollection<string> Values(IQueryCollection query, string key) =>
        query.TryGetValue(key, out var values) ? values.Where(value => value is not null).Select(value => value!).ToArray() : [];
}

internal readonly record struct QueryBindingError(string Name, string Reason);

internal sealed record InvalidSecretQuery(int StatusCode, string Message, Dictionary<string, string[]> Errors);
