namespace FloodAI.Business.Forecasting;

public sealed record HistoricalFlowThresholds(double? P90M3s, double? P95M3s, double? P99M3s);

public sealed record FlowSignalAssessment(string FlowSignal, string FlowSignalLabel,
    HistoricalFlowThresholds HistoricalPercentileThresholds, string? ExceededThreshold,
    double? DischargeToP95Ratio, string? SignalMethod)
{
    public bool IsOfficialWarning => false;
}

public sealed record FlowDayChange(double AdjacentDischargeM3s, double ChangeM3s, double? ChangePercent);

public sealed record FlowForecastRevision(DateTimeOffset PreviousForecastFetchedAt,
    double PreviousForecastDischargeM3s, double CurrentForecastDischargeM3s,
    double RevisionM3s, double? RevisionPercent, string RevisionDirection, string ProviderRunRelation);

public sealed record FlowDailyForecast(DateOnly TargetDateUtc, int DaysFromRetrievalDateUtc,
    double DischargeM3s, FlowEnsemble? Ensemble, string FlowSignal, string FlowSignalLabel,
    HistoricalFlowThresholds HistoricalPercentileThresholds, string? ExceededThreshold,
    double? DischargeToP95Ratio, string? SignalMethod, bool IsOfficialWarning,
    FlowDayChange? ChangeFromPreviousDay, FlowDayChange? ChangeToNextDay, FlowForecastRevision? Revision);

public sealed record FlowThresholdRun(DateOnly? FirstDateUtc, int? DayCount, int? LongestConsecutiveDays);
public sealed record FlowThresholdSummary(FlowThresholdRun P90, FlowThresholdRun P95, FlowThresholdRun P99);

public sealed record FlowForecastSummary(DateOnly ForecastPeriodStartUtc, DateOnly ForecastPeriodEndUtc,
    DateOnly PeakDateUtc, double PeakDischargeM3s, string OverallFlowSignal, string Trend,
    DateOnly? FirstHighFlowDateUtc, int? HighFlowDayCount, int? ExtremeFlowDayCount,
    int? ConsecutiveHighFlowDays, FlowThresholdSummary ThresholdExceedances,
    string SummaryMessage, string DataQualityStatus);

public sealed record FlowForecastQuality(string Status, string FreshnessStatus, string GridVerificationStatus,
    bool IsStale, DateTimeOffset? FallbackSnapshotFetchedAt, string? FallbackSource,
    string ProviderRunRelation, IReadOnlyList<string> Limitations);

public sealed record FlowSourceDetails(string Provider, string Model);

