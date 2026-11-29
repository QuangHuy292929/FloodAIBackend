using System.ComponentModel.DataAnnotations;
using FloodAI.Business.Community;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace FloodAI.Api.Community;

public sealed record ModerationDecisionRequest([StringLength(1000)] string? Reason);
public sealed record ModerationResolveRequest(
    [Required, StringLength(16)] string Resolution,
    [Required, StringLength(1000)] string Reason);

internal static class ModerationRequests
{
    internal static ModerationDecision? ParseDecision(string decision, string? reason, ModelStateDictionary modelState)
    {
        var parsed = decision.ToLowerInvariant() switch
        {
            "approve" => ModerationDecision.Approve,
            "reject" => ModerationDecision.Reject,
            "hide" => ModerationDecision.Hide,
            _ => (ModerationDecision?)null
        };
        if (parsed is null)
        {
            modelState.AddModelError("decision", "Use approve, reject or hide.");
            return null;
        }
        if (parsed != ModerationDecision.Approve && string.IsNullOrWhiteSpace(reason))
        {
            modelState.AddModelError("reason", "Provide a reason to reject or hide content.");
            return null;
        }
        return parsed;
    }

    internal static string? ParseResolution(string value, ModelStateDictionary modelState)
    {
        var resolution = value.Trim().ToUpperInvariant();
        if (resolution is CommunityRules.ReportResolved or CommunityRules.ReportDismissed)
            return resolution;

        modelState.AddModelError("resolution", "Use RESOLVED or DISMISSED.");
        return null;
    }
}
