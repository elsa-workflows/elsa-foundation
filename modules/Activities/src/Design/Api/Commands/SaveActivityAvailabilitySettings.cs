using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Options;

namespace Elsa.Activities.Design.Api.Commands;

internal sealed record SaveActivityAvailabilitySettings(
    string? Scope,
    ActivityAvailabilityManagementMode Mode,
    ActivityAvailabilityRuleSet? Rules
);
