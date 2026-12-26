using Elsa.Workflows.Design.Core.Contracts;

namespace Elsa.Workflows.Design.Api.Services;

internal interface IActivityInputOptionsProviderResolver
{
    IActivityInputOptionsProvider? Find(string key);
}
