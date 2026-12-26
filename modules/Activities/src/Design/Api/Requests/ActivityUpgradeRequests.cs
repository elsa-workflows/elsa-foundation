using Elsa.Activities.Design.Api.Models;

namespace Elsa.Activities.Design.Api.Requests;

internal sealed record GetActivityUpgradePlan(string PlanId);

internal sealed record GetActivityUpgradeApplyReceipt(
    string PlanId,
    string ReceiptId);
