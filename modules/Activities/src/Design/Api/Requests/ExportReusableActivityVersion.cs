namespace Elsa.Activities.Design.Api.Requests;

/// <summary>Asks for a published activity version as a JSON activity catalog that another host loads.</summary>
internal sealed record ExportReusableActivityVersion(string VersionId);
