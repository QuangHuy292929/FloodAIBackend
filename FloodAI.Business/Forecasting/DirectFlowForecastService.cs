using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FloodAI.Business.Forecasting;

public sealed class FlowForecastUnavailableException(Exception inner)
    : Exception("GloFAS Direct is currently unavailable.", inner)
{
    public FlowForecastQuality DataQuality => InnerException is FlowProviderGridException
        ? new("UNVERIFIED_GRID", "UNKNOWN", "UNVERIFIED", false, null, null, "UNKNOWN", ["PROVIDER_GRID_MISMATCH"])
        : new("UNAVAILABLE", "UNKNOWN", "UNKNOWN", false, null, null, "UNKNOWN", ["NO_USABLE_FORECAST"]);
}

internal sealed class FlowProviderGridException() : JsonException("Provider grid does not match the registered grid.");

public sealed class DirectFlowForecastService(IHttpClientFactory clients, TimeProvider clock, IMemoryCache cache,
    FlowForecastSnapshotStore snapshots, ILogger<DirectFlowForecastService> logger, IOptions<DirectFlowOptions>? configuration = null,
    ForecastLocationRegistry? registry = null, GlofasDataProvider? dataProvider = null)
{
    public const string ClientName = GlofasDataProvider.ClientName;
    private const int ForecastDays = 8;
    private readonly DirectFlowOptions options = configuration?.Value ?? new();
    private readonly ForecastLocationRegistry locations = registry ?? ForecastLocationRegistry.Default;
    private readonly GlofasDataProvider provider = dataProvider ?? new(clients, clock, cache, configuration);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> gates = new();

    private sealed record RetryFailure(DateTimeOffset Until, Exception Error);

    public ForecastLocation? FindLocation(string code) => locations.FindLocation(code);

    public async Task<DirectFlowForecast> GetAsync(string stationCode, CancellationToken cancellationToken)
    {
        var station = locations.FindLocation(stationCode);
        if (station is not { SupportsDirectFlow: true }) throw new ArgumentException("Unsupported flow location.");
        var gate = gates.GetOrAdd(station.Code, static _ => new SemaphoreSlim(1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var cacheKey = (nameof(DirectFlowForecastService), station.Code);
            var now = clock.GetUtcNow();
            var utcDate = DateOnly.FromDateTime(now.UtcDateTime);
            if (cache.TryGetValue<DirectFlowForecast>(cacheKey, out var cached)
                && cached is not null && cached.Predictions[0].TargetDateUtc == utcDate
                && now >= cached.FetchedAt && now - cached.FetchedAt <= options.FreshFor)
            {
                return ApplyQuality(cached, null, now);
            }
            var failureKey = (nameof(DirectFlowForecastService), station.Code, utcDate);
            if (cache.TryGetValue<RetryFailure>(failureKey, out var retry) && retry is not null && now < retry.Until)
            {
                var fallback = await FallbackAsync(station, cached, now, cancellationToken);
                return fallback ?? throw new FlowForecastUnavailableException(retry.Error);
            }

            try
            {
                var result = await FetchAsync(station, cancellationToken);
                cache.Set(cacheKey, result, options.MaxFallbackAge);
                return result;
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested
                && error is HttpRequestException or IOException or UnauthorizedAccessException
                    or JsonException or OperationCanceledException)
            {
                now = clock.GetUtcNow();
                cache.Set(failureKey, new RetryFailure(now + options.RetryAfterFailure, error), options.RetryAfterFailure);
                logger.LogWarning(error, "GloFAS Direct fetch or snapshot failed for {StationCode}.", station.Code);
                var fallback = await FallbackAsync(station, cached, now, cancellationToken);
                return fallback ?? throw new FlowForecastUnavailableException(error);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<DirectFlowForecast?> FallbackAsync(ForecastLocation station, DirectFlowForecast? cached,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        bool CanServe(DirectFlowForecast value) => value.FetchedAt <= now
            && now - value.FetchedAt <= options.MaxFallbackAge
            && ForecastDataQualityEvaluator.Complete(value.Predictions, DateOnly.FromDateTime(now.UtcDateTime));
        if (cached is not null && CanServe(cached)) return ApplyQuality(cached, null, now, fallback: true);

        var history = await snapshots.ReadRecentAsync(station, now, cancellationToken);
        var previous = history.FirstOrDefault(CanServe);
        return previous is null ? null : Analyze(previous, history, now, fallback: true);
    }

    private DirectFlowForecast ApplyQuality(DirectFlowForecast forecast, DirectFlowForecast? previous,
        DateTimeOffset now, bool fallback = false)
    {
        var quality = ForecastDataQualityEvaluator.Evaluate(forecast, previous, now, options, fallback: fallback);
        return forecast with
        {
            DataQuality = quality,
            Summary = forecast.Summary is { } summary ? summary with { DataQualityStatus = quality.Status } : null
        };
    }

    private DirectFlowForecast Analyze(DirectFlowForecast forecast, IReadOnlyList<DirectFlowForecast> history,
        DateTimeOffset now, bool fallback = false)
    {
        var days = forecast.Predictions;
        var daily = new FlowDailyForecast[days.Count];
        for (var i = 0; i < days.Count; i++)
        {
            var day = days[i];
            var signal = FlowRiskEngine.Assess(day.DischargeM3s, forecast.ModelVersion, forecast.Grid.Id, forecast.FlowRiskReference);
            var prior = i == 0 ? null : days[i - 1];
            var next = i == days.Count - 1 ? null : days[i + 1];
            daily[i] = new(day.TargetDateUtc, day.DaysFromRetrievalDateUtc, day.DischargeM3s, day.Ensemble,
                signal.FlowSignal, signal.FlowSignalLabel, signal.HistoricalPercentileThresholds, signal.ExceededThreshold,
                signal.DischargeToP95Ratio, signal.SignalMethod, signal.IsOfficialWarning,
                prior is null ? null : ForecastTrendAnalyzer.Change(prior.DischargeM3s, day.DischargeM3s, prior.DischargeM3s),
                next is null ? null : ForecastTrendAnalyzer.Change(day.DischargeM3s, next.DischargeM3s, next.DischargeM3s),
                ForecastRevisionAnalyzer.Compare(forecast, day, history));
        }

        var peak = daily.MaxBy(day => day.DischargeM3s)!;
        var thresholds = peak.HistoricalPercentileThresholds;
        var p90 = ForecastTrendAnalyzer.Count(days, thresholds.P90M3s);
        var p95 = ForecastTrendAnalyzer.Count(days, thresholds.P95M3s);
        var p99 = ForecastTrendAnalyzer.Count(days, thresholds.P99M3s);
        var trend = ForecastTrendAnalyzer.Trend(days, options);
        var afterPeak = days.Skip(peak.DaysFromRetrievalDateUtc).ToArray();
        var displayDate = peak.TargetDateUtc.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        var message = $"{forecast.StationName} có lưu lượng dự báo đạt đỉnh vào ngày {displayDate} (GMT).";
        if (peak.ExceededThreshold is { } crossed)
            message += $" Lưu lượng dự báo đạt hoặc vượt {crossed} của lịch sử ô lưới GloFAS.";
        if (ForecastTrendAnalyzer.Trend(afterPeak, options) == "FALLING")
            message += " Chuỗi dự báo có xu hướng giảm sau đỉnh.";
        var summary = new FlowForecastSummary(days[0].TargetDateUtc, days[^1].TargetDateUtc,
            peak.TargetDateUtc, peak.DischargeM3s, peak.FlowSignal, trend, p95.FirstDateUtc, p95.DayCount,
            p99.DayCount, p95.LongestConsecutiveDays, new(p90, p95, p99), message, "VALID");
        var analyzed = forecast with { DailyForecasts = daily, Summary = summary };
        return ApplyQuality(analyzed, history.FirstOrDefault(item => ForecastRevisionAnalyzer.Compatible(forecast, item)),
            now, fallback);
    }

    private async Task<DirectFlowForecast> FetchAsync(ForecastLocation station, CancellationToken cancellationToken)
    {
        var source = await provider.GetAsync(station, cancellationToken);
        var (requestUri, body, fetchedAt, before, after) = source;
        using var document = JsonDocument.Parse(body);
        var predictions = ReadPredictions(document.RootElement, station, fetchedAt);
        var update = (before, after) switch
        {
            (null, _) or (_, null) => new FlowProviderUpdate("UNAVAILABLE", null, null, null),
            _ when before != after => new FlowProviderUpdate("CHANGED_DURING_FETCH", null, null, null),
            _ when after.AvailableAt > fetchedAt => new FlowProviderUpdate("UPDATE_NEWER_THAN_FETCH", null, null, null),
            _ => new FlowProviderUpdate("MODEL_LEVEL_METADATA", after.InitializedAt, after.AvailableAt, after.ModifiedAt)
        };
        var id = $"{fetchedAt:yyyyMMddTHHmmssfffffffZ}-{Guid.NewGuid():N}";
        var local = options.UsesLisflood;
        var result = new DirectFlowForecast(station.Code, station.Name, station.BasinCode,
            station.RiverBranchCode, local ? GlofasDataProvider.LisfloodSource : station.Provider,
            local ? GlofasDataProvider.LisfloodProduct : GlofasDataProvider.ForecastProduct,
            local ? "https://github.com/ec-jrc/lisflood-code" : "https://open-meteo.com/en/docs/flood-api",
            station.ModelVersion, "m3/s",
            "GMT_PROVIDER_DAILY_LABEL", station.VerifiedGrid, station.Reference!, fetchedAt, update, id, predictions,
            ["MODEL_GRID_REFERENCE", "MODEL_MINOR_VERSION_UNAVAILABLE", "SERIES_ISSUE_TIME_UNAVAILABLE",
             "RETRIEVAL_DAY_OFFSET_NOT_MODEL_LEAD", "CONSOLIDATED_V4_PERCENTILE_SIGNAL",
             "NO_VALIDATED_WATER_LEVEL_OR_OFFICIAL_ALERT", "NO_INDEPENDENT_OPERATIONAL_SKILL_EVALUATION",
             ..(local ? ["LISFLOOD_LOCAL_RUN", "RAINFALL_FORCING_OPEN_METEO_FORECAST",
                 "LISFLOOD_NOT_LOCALLY_CALIBRATED"] : Array.Empty<string>())]);
        var previous = await snapshots.ReadRecentAsync(station, fetchedAt, cancellationToken);
        result = Analyze(result, previous, fetchedAt);
        await snapshots.SaveAsync(result, requestUri, Convert.ToHexStringLower(SHA256.HashData(body)),
            before, after, body, cancellationToken);
        return result;
    }

    internal static FlowForecastDay[] ReadPredictions(JsonElement root, ForecastLocation station, DateTimeOffset fetchedAt)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException("Invalid provider payload.");
        if (!Number(root, "latitude", out var lat) || !Number(root, "longitude", out var lon)
            || Math.Abs(lat - station.VerifiedGrid.Latitude) >= .002 || Math.Abs(lon - station.VerifiedGrid.Longitude) >= .002)
            throw new FlowProviderGridException();

        if (!Number(root, "utc_offset_seconds", out var offset) || offset != 0
            || !root.TryGetProperty("daily", out var daily) || daily.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("daily_units", out var units) || units.ValueKind != JsonValueKind.Object
            || !daily.TryGetProperty("time", out var dates) || dates.ValueKind != JsonValueKind.Array
            || dates.GetArrayLength() != ForecastDays)
        {
            throw new JsonException("Invalid grid, UTC offset or daily forecast shape.");
        }

        var q = Discharges(daily, units, "river_discharge", required: true)!;
        var mean = Discharges(daily, units, "river_discharge_mean");
        var median = Discharges(daily, units, "river_discharge_median");
        var p25 = Discharges(daily, units, "river_discharge_p25");
        var p75 = Discharges(daily, units, "river_discharge_p75");
        var start = DateOnly.FromDateTime(fetchedAt.UtcDateTime);
        var results = new FlowForecastDay[ForecastDays];
        for (var i = 0; i < ForecastDays; i++)
        {
            if (dates[i].ValueKind != JsonValueKind.String
                || !DateOnly.TryParseExact(dates[i].GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var target)
                || target != start.AddDays(i))
            {
                throw new JsonException("Forecast dates are not consecutive UTC dates starting at retrieval.");
            }

            if (p25?[i] > p75?[i] || p25?[i] > median?[i] || median?[i] > p75?[i])
            {
                throw new JsonException("Invalid flow ensemble order.");
            }
            var stats = new FlowEnsemble(mean?[i], median?[i], p25?[i], p75?[i]);
            var discharge = q[i]!.Value;
            var signal = FlowRiskEngine.Assess(discharge, station.ModelVersion, station.VerifiedGrid.Id, station.Reference).FlowSignal;
            if (signal == "NORMAL_FLOW") signal = "BELOW_P90";
            results[i] = new FlowForecastDay(target, i, discharge, signal,
                stats is { MeanM3s: null, MedianM3s: null, P25M3s: null, P75M3s: null } ? null : stats);
        }
        return results;
    }

    private static double?[]? Discharges(JsonElement daily, JsonElement units, string name, bool required = false)
    {
        if (!daily.TryGetProperty(name, out var items) && !required) return null;
        if (!units.TryGetProperty(name, out var unit) || unit.ValueKind != JsonValueKind.String
            || unit.GetString() != "m³/s" || items.ValueKind != JsonValueKind.Array
            || items.GetArrayLength() != ForecastDays)
        {
            throw new JsonException($"Missing, incomplete or invalid discharge column: {name}.");
        }

        var values = new double?[ForecastDays];
        for (var i = 0; i < ForecastDays; i++)
        {
            if (items[i].ValueKind == JsonValueKind.Null && !required) continue;
            if (items[i].ValueKind != JsonValueKind.Number || !items[i].TryGetDouble(out var value)
                || !double.IsFinite(value) || value < 0)
            {
                throw new JsonException($"Invalid discharge in {name}.");
            }
            values[i] = value;
        }
        return values;
    }

    private static bool Number(JsonElement root, string property, out double value)
    {
        value = default;
        return root.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.Number
            && element.TryGetDouble(out value) && double.IsFinite(value);
    }
}
