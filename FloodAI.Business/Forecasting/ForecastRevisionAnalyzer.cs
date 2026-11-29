namespace FloodAI.Business.Forecasting;

public static class ForecastRevisionAnalyzer
{
    public static bool Compatible(DirectFlowForecast current, DirectFlowForecast previous) =>
        previous.FetchedAt < current.FetchedAt && previous.StationCode == current.StationCode
        && previous.Grid is not null && previous.Grid.Id == current.Grid.Id
        && Math.Abs(previous.Grid.Latitude - current.Grid.Latitude) < .002
        && Math.Abs(previous.Grid.Longitude - current.Grid.Longitude) < .002
        && previous.Source == current.Source && previous.SourceProduct == current.SourceProduct
        && previous.ModelVersion == current.ModelVersion && previous.DischargeUnit == current.DischargeUnit
        && previous.DayBasis == current.DayBasis;

    public static string RunRelation(FlowProviderUpdate? current, FlowProviderUpdate? previous)
    {
        if (!ForecastDataQualityEvaluator.MetadataValid(current) || !ForecastDataQualityEvaluator.MetadataValid(previous))
            return "UNKNOWN";
        var difference = current!.ModelInitializedAt!.Value.CompareTo(previous!.ModelInitializedAt!.Value);
        return difference switch { 0 => "SAME_PROVIDER_RUN_METADATA", > 0 => "NEWER_PROVIDER_RUN_METADATA",
            _ => "OLDER_PROVIDER_RUN_METADATA" };
    }

    public static FlowForecastRevision? Compare(DirectFlowForecast current, FlowForecastDay day,
        IReadOnlyList<DirectFlowForecast> history)
    {
        foreach (var snapshot in history.OrderByDescending(s => s.FetchedAt))
        {
            if (!Compatible(current, snapshot) || snapshot.Predictions is null) continue;
            var prior = snapshot.Predictions.FirstOrDefault(d => d.TargetDateUtc == day.TargetDateUtc);
            if (prior is null || !double.IsFinite(prior.DischargeM3s) || prior.DischargeM3s < 0) continue;
            var delta = day.DischargeM3s - prior.DischargeM3s;
            return new(snapshot.FetchedAt, prior.DischargeM3s, day.DischargeM3s, delta,
                ForecastTrendAnalyzer.Percent(prior.DischargeM3s, delta),
                delta > 0 ? "INCREASED" : delta < 0 ? "DECREASED" : "UNCHANGED",
                RunRelation(current.ProviderUpdate, snapshot.ProviderUpdate));
        }
        return null;
    }
}

