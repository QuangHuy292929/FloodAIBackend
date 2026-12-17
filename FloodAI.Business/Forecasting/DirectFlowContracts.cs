namespace FloodAI.Business.Forecasting;

public sealed record FlowGrid(string Id, double Latitude, double Longitude, double UpstreamAreaKm2)
{
    public bool Verified { get; init; } = true;
}

public sealed record FlowRiskReference(string ForecastModelVersion, string HistoryProduct, string GridId,
    DateOnly StartDate, DateOnly EndDate, string Method, string HistorySha256,
    double? P90M3s, double? P95M3s, double? P99M3s)
{
    public int? SampleCount { get; init; }
    public DateTimeOffset? VerifiedAt { get; init; }
    public string BaselinePeriodScope => "ALL_YEAR";
}

public sealed record FlowEnsemble(double? MeanM3s, double? MedianM3s, double? P25M3s, double? P75M3s)
{
    public double? InterquartileWidthM3s => P75M3s - P25M3s;
}

public sealed record FlowForecastDay(DateOnly TargetDateUtc, int DaysFromRetrievalDateUtc,
    double DischargeM3s, string FlowSignal, FlowEnsemble? Ensemble);

public sealed record FlowProviderUpdate(string Status, DateTimeOffset? ModelInitializedAt,
    DateTimeOffset? ModelUpdateAvailableAt, DateTimeOffset? ModelDataModifiedAt);

public sealed record DirectFlowForecast(string StationCode, string StationName, string BasinCode,
    string RiverBranchCode, string Source, string SourceProduct, string SourceUrl, string ModelVersion,
    string DischargeUnit, string DayBasis, FlowGrid Grid, FlowRiskReference FlowRiskReference,
    DateTimeOffset FetchedAt, FlowProviderUpdate ProviderUpdate, string SnapshotId,
    IReadOnlyList<FlowForecastDay> Predictions, IReadOnlyList<string> Limitations)
{
    public FlowSourceDetails SourceDetails => new(Source == GlofasDataProvider.LisfloodSource ? "LISFLOOD_LOCAL" : "OPEN_METEO", "GLOFAS");
    public FlowForecastSummary? Summary { get; init; }
    public IReadOnlyList<FlowDailyForecast>? DailyForecasts { get; init; }
    public FlowForecastQuality? DataQuality { get; init; }
    public bool IsOfficialFloodWarning => false;
    public string ForecastMode => "DIRECT";
    public string DataOrigin => "MODEL_FORECAST";
    public DateTimeOffset? IssuedAt => null;
    public double? WaterLevelM => null;
    public string? OfficialAlertLevel => null;
}

