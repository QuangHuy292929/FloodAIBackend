namespace FloodAI.Business.Forecasting;

public static class ForecastDataQualityEvaluator
{
    public static bool Complete(IReadOnlyList<FlowForecastDay>? days, DateOnly start)
    {
        if (days is not { Count: 8 }) return false;
        for (var i = 0; i < days.Count; i++)
        {
            var day = days[i];
            if (day is null || day.TargetDateUtc.DayNumber - start.DayNumber != i
                || day.DaysFromRetrievalDateUtc != i || !double.IsFinite(day.DischargeM3s)
                || day.DischargeM3s < 0) return false;
        }
        return true;
    }

    public static bool MetadataValid(FlowProviderUpdate? update) =>
        update is { Status: "MODEL_LEVEL_METADATA", ModelInitializedAt: not null,
            ModelUpdateAvailableAt: not null, ModelDataModifiedAt: not null }
        && update.ModelInitializedAt <= update.ModelUpdateAvailableAt
        && update.ModelInitializedAt <= update.ModelDataModifiedAt;

    public static FlowForecastQuality Evaluate(DirectFlowForecast forecast, DirectFlowForecast? previous,
        DateTimeOffset now, DirectFlowOptions options, bool verified = true, bool fallback = false)
    {
        var limitations = forecast.Limitations.ToList();
        var complete = Complete(forecast.Predictions, DateOnly.FromDateTime(forecast.FetchedAt.UtcDateTime));
        var metadata = MetadataValid(forecast.ProviderUpdate)
            && forecast.ProviderUpdate.ModelUpdateAvailableAt <= forecast.FetchedAt;
        var ensemble = complete && forecast.Predictions.All(day => day.Ensemble is
            { MeanM3s: not null, MedianM3s: not null, P25M3s: not null, P75M3s: not null });
        var relation = previous is null ? forecast.DataQuality?.ProviderRunRelation ?? "UNKNOWN"
            : ForecastRevisionAnalyzer.RunRelation(forecast.ProviderUpdate, previous.ProviderUpdate);
        var stale = fallback || (metadata && (now - forecast.ProviderUpdate.ModelUpdateAvailableAt!.Value
            > options.MaxProviderUpdateAge || relation == "OLDER_PROVIDER_RUN_METADATA"));
        if (!metadata) limitations.Add("PROVIDER_METADATA_UNVERIFIED");
        if (!ensemble) limitations.Add("ENSEMBLE_INCOMPLETE");
        if (fallback) limitations.Add("STALE_SNAPSHOT_FALLBACK");
        if (!fallback && stale) limitations.Add("PROVIDER_UPDATE_OLD_OR_REGRESSED");
        var status = !verified ? "UNVERIFIED_GRID" : !complete ? "UNAVAILABLE"
            : stale ? "STALE" : !metadata || !ensemble ? "PARTIAL" : "VALID";
        var freshness = stale ? "STALE" : !metadata ? "UNKNOWN" : relation == "UNKNOWN"
            ? "PROVIDER_UPDATE_AVAILABLE" : relation;
        return new(status, freshness, verified ? "VERIFIED" : "UNVERIFIED", stale,
            fallback ? forecast.FetchedAt : null, fallback ? "SAVED_GLOFAS_SNAPSHOT" : null,
            relation, limitations);
    }
}

