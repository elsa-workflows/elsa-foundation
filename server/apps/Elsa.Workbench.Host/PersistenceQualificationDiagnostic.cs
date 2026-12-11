#if ELSA_DASHBOARD_QUALIFICATION
using Microsoft.Data.Sqlite;

namespace Elsa.Workbench;

internal static class PersistenceQualificationDiagnostic
{
    private const string ObserverKey = "Elsa.Qualification.6814.Persistence";
    private const string Marker = "ux-6814-persistence";

    internal static void Enable(WebApplication app)
    {
        Console.WriteLine($"{Marker} enabled");
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            if (HttpMethods.IsPost(request.Method) && request.Path == "/design/activities/definitions")
                Observe(context, "activity-create-409", StatusCodes.Status409Conflict);
            else if (HttpMethods.IsPut(request.Method) && request.Path.StartsWithSegments("/design/workflows/drafts"))
                Observe(context, "workflow-draft-replace-500", StatusCodes.Status500InternalServerError);
            await next(context);
        });
    }

    private static void Observe(HttpContext context, string operation, int status)
    {
        (string Type, int? Code)? failure = null;
        context.Items[ObserverKey] = (Action<Exception>)(exception =>
        {
            failure = (exception.GetType().Name, null);
            for (Exception? cause = exception; cause is not null; cause = cause.InnerException)
            {
                if (cause is not SqliteException sqlite) continue;
                failure = (nameof(SqliteException), sqlite.SqliteExtendedErrorCode);
                break;
            }
        });
        context.Response.OnCompleted(() =>
        {
            var trace = context.TraceIdentifier;
            if (context.Response.StatusCode == status && failure is { } observed &&
                trace.Length is > 0 and <= 128 && trace.All(c => char.IsAsciiLetterOrDigit(c) || c is ':' or '-') &&
                observed.Type.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            {
                var code = observed.Code?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-";
                Console.WriteLine($"{Marker} {operation} {trace} {observed.Type} {code}");
            }
            return Task.CompletedTask;
        });
    }
}
#endif
