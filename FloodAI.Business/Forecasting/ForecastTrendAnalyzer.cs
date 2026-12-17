namespace FloodAI.Business.Forecasting;

public sealed class DirectFlowOptions
{
    public double StableAbsoluteM3s { get; set; } = 10;
    public double StableRelativeFraction { get; set; } = .05;
    public double MinimumDirectionalShare { get; set; } = .67;
    public TimeSpan FreshFor { get; set; } = TimeSpan.FromMinutes(15);
    public TimeSpan MaxFallbackAge { get; set; } = TimeSpan.FromHours(6);
    public TimeSpan RetryAfterFailure { get; set; } = TimeSpan.FromMinutes(1);
    public TimeSpan MaxProviderUpdateAge { get; set; } = TimeSpan.FromHours(48);

    /// <summary>OPEN_METEO (mặc định) hoặc LISFLOOD (service LISFLOOD cục bộ, cùng hình dạng Open-Meteo Flood API).</summary>
    public string Engine { get; set; } = GlofasDataProvider.EngineOpenMeteo;
    public string? LisfloodBaseUrl { get; set; }
    public bool UsesLisflood => Engine == GlofasDataProvider.EngineLisflood;

    public bool PrefetchEnabled { get; set; }
    public TimeSpan PrefetchInterval { get; set; } = TimeSpan.FromMinutes(30);

    public bool IsValid() => (Engine == GlofasDataProvider.EngineOpenMeteo
            || Engine == GlofasDataProvider.EngineLisflood && Uri.TryCreate(LisfloodBaseUrl, UriKind.Absolute, out var lisflood)
                && lisflood.Scheme is "http" or "https")
        && double.IsFinite(StableAbsoluteM3s) && StableAbsoluteM3s >= 0
        && StableRelativeFraction is >= 0 and <= 1 && MinimumDirectionalShare is > .5 and <= 1
        && FreshFor > TimeSpan.Zero && MaxFallbackAge >= FreshFor && MaxFallbackAge <= TimeSpan.FromDays(1)
        && RetryAfterFailure > TimeSpan.Zero && MaxProviderUpdateAge > TimeSpan.Zero
        && PrefetchInterval >= TimeSpan.FromMinutes(15) && PrefetchInterval <= TimeSpan.FromDays(1);
}

public static class ForecastTrendAnalyzer
{
    public static string Trend(IReadOnlyList<FlowForecastDay> days, DirectFlowOptions options)
    {
        if (days.Count < 3) return "UNKNOWN";
        var rising = 0;
        var falling = 0;
        for (var i = 1; i < days.Count; i++)
        {
            var previous = days[i - 1];
            var current = days[i];
            if (current.TargetDateUtc.DayNumber != previous.TargetDateUtc.DayNumber + 1
                || !Valid(previous.DischargeM3s) || !Valid(current.DischargeM3s))
            {
                return "UNKNOWN";
            }
            var change = current.DischargeM3s - previous.DischargeM3s;
            var tolerance = Math.Max(options.StableAbsoluteM3s,
                options.StableRelativeFraction * previous.DischargeM3s);
            if (change > tolerance) rising++;
            if (change < -tolerance) falling++;
        }
        if (rising == 0 && falling == 0) return "STABLE";
        var required = options.MinimumDirectionalShare * (days.Count - 1);
        if (rising >= 2 && rising >= required) return "RISING";
        if (falling >= 2 && falling >= required) return "FALLING";
        return "FLUCTUATING";
    }

    public static FlowDayChange Change(double from, double to, double adjacent)
        => new(adjacent, to - from, Percent(from, to - from));

    public static double? Percent(double basis, double difference)
    {
        if (basis <= 0) return null;
        var percent = difference / basis * 100;
        return double.IsFinite(percent) ? percent : null;
    }

    public static FlowThresholdRun Count(IReadOnlyList<FlowForecastDay> days, double? threshold)
    {
        if (threshold is null) return new(null, null, null);
        DateOnly? first = null;
        var count = 0;
        var current = 0;
        var longest = 0;
        foreach (var day in days)
        {
            if (day.DischargeM3s < threshold)
            {
                current = 0;
                continue;
            }
            first ??= day.TargetDateUtc;
            count++;
            longest = Math.Max(longest, ++current);
        }
        return new(first, count, longest);
    }

    private static bool Valid(double value) => double.IsFinite(value) && value >= 0;
}
