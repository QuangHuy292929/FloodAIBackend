namespace FloodAI.Business.Forecasting;

public static class FlowRiskEngine
{
    public static string Evaluate(double discharge, string modelVersion, string gridId, FlowRiskReference reference)
    {
        var signal = Assess(discharge, modelVersion, gridId, reference);
        if (signal.FlowSignal == "UNKNOWN" || signal.HistoricalPercentileThresholds is
            { P90M3s: null } or { P95M3s: null } or { P99M3s: null })
            throw new ArgumentException("Invalid flow value or incompatible historical reference.");
        return signal.FlowSignal == "NORMAL_FLOW" ? "BELOW_P90" : signal.FlowSignal;
    }

    public static FlowSignalAssessment Assess(double discharge, string modelVersion,
        string gridId, FlowRiskReference? reference)
    {
        var thresholds = Thresholds(modelVersion, gridId, reference);
        if (!double.IsFinite(discharge) || discharge < 0)
            return new("UNKNOWN", "Chưa xác định tín hiệu dòng chảy", thresholds, null, null, null);

        var ratio = thresholds.P95M3s is > 0 ? discharge / thresholds.P95M3s.Value : (double?)null;
        if (ratio is double value && !double.IsFinite(value)) ratio = null;
        var (signal, label, exceeded) = discharge switch
        {
            _ when discharge >= thresholds.P99M3s =>
                ("EXTREME_FLOW_SIGNAL", "Lưu lượng rất cao so với lịch sử mô hình", "P99"),
            _ when discharge >= thresholds.P95M3s =>
                ("HIGH_FLOW", "Lưu lượng cao so với lịch sử mô hình", "P95"),
            _ when discharge >= thresholds.P90M3s =>
                ("ELEVATED_FLOW", "Lưu lượng cao hơn thông thường so với lịch sử mô hình", "P90"),
            _ when thresholds.P90M3s is not null =>
                ("NORMAL_FLOW", "Lưu lượng dưới P90 của lịch sử mô hình", (string?)null),
            _ => ("UNKNOWN", "Chưa xác định tín hiệu dòng chảy", (string?)null)
        };
        return new(signal, label, thresholds, exceeded, ratio,
            signal == "UNKNOWN" ? null : "HISTORICAL_FLOW_PERCENTILE");
    }

    private static HistoricalFlowThresholds Thresholds(string version, string grid, FlowRiskReference? reference)
    {
        if (reference is null || version != GlofasDataProvider.ModelVersion
            || reference.ForecastModelVersion != version || reference.GridId != grid
            || reference.HistoryProduct != GlofasDataProvider.HistoryProduct
            || !Valid(reference.P90M3s) || !Valid(reference.P95M3s) || !Valid(reference.P99M3s)
            || reference.P90M3s > reference.P95M3s || reference.P90M3s > reference.P99M3s
            || reference.P95M3s > reference.P99M3s)
            return new(null, null, null);
        return new(reference.P90M3s, reference.P95M3s, reference.P99M3s);
    }

    private static bool Valid(double? number) => number is null ||
        (double.IsFinite(number.Value) && number.Value >= 0);
}
