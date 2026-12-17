using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FloodAI.Business.Forecasting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FloodAI.Tests;

public sealed class DirectFlowForecastTests
{
    [Theory]
    [InlineData(0, "BELOW_P90")]
    [InlineData(10, "ELEVATED_FLOW")]
    [InlineData(20, "HIGH_FLOW")]
    [InlineData(30, "EXTREME_FLOW_SIGNAL")]
    public void RiskBoundaryUsesInclusivePercentile(double value, string expected)
    {
        var reference = new FlowRiskReference("glofas_v4", "consolidated_v4", "cell",
            new DateOnly(1997, 1, 1), new DateOnly(2012, 12, 31), "linear", "test", 10, 20, 30);
        Assert.Equal(expected, FlowRiskEngine.Evaluate(value, "glofas_v4", "cell", reference));
        Assert.Throws<ArgumentException>(() => FlowRiskEngine.Evaluate(value, "glofas_v5", "cell", reference));
        Assert.Throws<ArgumentException>(() => FlowRiskEngine.Evaluate(value, "glofas_v4", "other", reference));
        Assert.Throws<ArgumentException>(() => FlowRiskEngine.Evaluate(value, "glofas_v4", "cell", reference with { P95M3s = 40 }));
        Assert.Throws<ArgumentException>(() => FlowRiskEngine.Evaluate(value, "glofas_v4", "cell",
            reference with { HistoryProduct = "consolidated_v5" }));
        Assert.Throws<ArgumentException>(() => FlowRiskEngine.Evaluate(double.NaN, "glofas_v4", "cell", reference));
    }

    [Fact]
    public async Task LisfloodEngineKeepsContractAndLabelsSource()
    {
        using var fixture = new ForecastFixture(options: new()
        {
            Engine = GlofasDataProvider.EngineLisflood, LisfloodBaseUrl = "http://127.0.0.1:8090/"
        });
        var forecast = await fixture.Service.GetAsync("nong_son", default);
        Assert.Equal("LISFLOOD_LOCAL", forecast.Source);
        Assert.Equal("lisflood_forecast", forecast.SourceProduct);
        Assert.Equal("LISFLOOD_LOCAL", forecast.SourceDetails.Provider);
        Assert.Equal(8, forecast.Predictions.Count);
        Assert.Contains("LISFLOOD_LOCAL_RUN", forecast.Limitations);
        Assert.Equal("glofas_v4:15.725:108.025", forecast.Grid.Id);
        Assert.True(new DirectFlowOptions { Engine = "LISFLOOD", LisfloodBaseUrl = "http://localhost:8090" }.IsValid());
        Assert.False(new DirectFlowOptions { Engine = "LISFLOOD" }.IsValid());
        Assert.False(new DirectFlowOptions { Engine = "OTHER" }.IsValid());
        var again = await fixture.Service.GetAsync("nong_son", default);
        Assert.Equal(forecast.SnapshotId, again.SnapshotId);
    }

    [Fact]
    public async Task FetchVerifiesSourceAndCoalescesAndArchivesSuccessfulRetrieval()
    {
        using var fixture = new ForecastFixture();
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(
            _ => fixture.Service.GetAsync("nong_son", default)));
        var forecast = results[0];
        Assert.All(results, f => Assert.Equal(forecast.SnapshotId, f.SnapshotId));
        Assert.Equal(1, fixture.Provider.FloodCalls);
        Assert.Equal("m3/s", forecast.DischargeUnit);
        Assert.Equal("OPEN_METEO_GLOFAS", forecast.Source);
        Assert.Equal("forecast_v4", forecast.SourceProduct);
        Assert.Equal("glofas_v4", forecast.ModelVersion);
        Assert.Equal("glofas_v4:15.725:108.025", forecast.Grid.Id);
        Assert.Equal("MODEL_LEVEL_METADATA", forecast.ProviderUpdate.Status);
        Assert.Null(forecast.IssuedAt);
        Assert.Null(forecast.OfficialAlertLevel);
        Assert.Null(forecast.WaterLevelM);
        Assert.Equal(8, forecast.Predictions.Count);
        Assert.Equal(new DateOnly(2026, 11, 29), forecast.Predictions[0].TargetDateUtc);
        Assert.Equal(7, forecast.Predictions[7].DaysFromRetrievalDateUtc);
        Assert.Equal(0, forecast.Predictions[0].DischargeM3s);
        Assert.Null(forecast.Predictions[0].Ensemble);

        var file = Assert.Single(Directory.EnumerateFiles(fixture.SnapshotRoot, "*.json", SearchOption.AllDirectories));
        using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(file));
        Assert.Equal(forecast.SnapshotId, document.RootElement.GetProperty("forecast").GetProperty("snapshotId").GetString());
        var raw = document.RootElement.GetProperty("providerResponseBase64").GetBytesFromBase64();
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(raw)),
            document.RootElement.GetProperty("sourceBodySha256").GetString());
        var query = QueryHelpers.ParseQuery(fixture.Provider.LastRequest!.Query);
        Assert.Equal("forecast_v4", query["models"].ToString());
        Assert.Equal("GMT", query["timezone"].ToString());
        Assert.Equal("15.725", query["latitude"].ToString());
        Assert.Equal("108.025", query["longitude"].ToString());

        var second = await fixture.Service.GetAsync("thanh_my", default);
        Assert.Equal("glofas_v4:15.725:107.775", second.Grid.Id);
        fixture.Clock.UtcNow = fixture.Clock.UtcNow.AddDays(1);
        var tomorrow = await fixture.Service.GetAsync("nong_son", default);
        Assert.NotEqual(forecast.SnapshotId, tomorrow.SnapshotId);
        Assert.Equal(new DateOnly(2026, 11, 30), tomorrow.Predictions[0].TargetDateUtc);
        Assert.Equal(3, fixture.Provider.FloodCalls);
    }

    [Theory]
    [InlineData("unit")]
    [InlineData("grid")]
    [InlineData("timezone")]
    [InlineData("date")]
    [InlineData("length")]
    [InlineData("negative")]
    [InlineData("null")]
    [InlineData("extreme-ensemble")]
    [InlineData("infinite")]
    [InlineData("malformed")]
    [InlineData("429")]
    [InlineData("timeout")]
    public async Task InvalidForecastFailsWithoutSnapshotAndThrottlesRetry(string failure)
    {
        using var fixture = new ForecastFixture { Provider = { Failure = failure } };
        await Assert.ThrowsAsync<FlowForecastUnavailableException>(() => fixture.Service.GetAsync("nong_son", default));
        await Assert.ThrowsAsync<FlowForecastUnavailableException>(() => fixture.Service.GetAsync("nong_son", default));
        Assert.Equal(1, fixture.Provider.FloodCalls);
        Assert.Empty(Directory.EnumerateFiles(fixture.SnapshotRoot, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("missing-metadata", "UNAVAILABLE")]
    [InlineData("changed-metadata", "CHANGED_DURING_FETCH")]
    [InlineData("future-metadata", "UPDATE_NEWER_THAN_FETCH")]
    public async Task MetadataIsAdvisoryAndDoesNotInventIssueTime(string failure, string status)
    {
        using var fixture = new ForecastFixture { Provider = { Failure = failure } };
        var result = await fixture.Service.GetAsync("nong_son", default);
        Assert.Equal(status, result.ProviderUpdate.Status);
        Assert.Null(result.IssuedAt);
        Assert.Null(result.ProviderUpdate.ModelInitializedAt);
    }

    [Fact]
    public async Task SnapshotFailureMakesForecastUnavailable()
    {
        using var fixture = new ForecastFixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.SnapshotRoot, "nong_son"), "block directory");
        await Assert.ThrowsAsync<FlowForecastUnavailableException>(() => fixture.Service.GetAsync("nong_son", default));
    }

    [Theory]
    [InlineData(9, "NORMAL_FLOW", null)]
    [InlineData(10, "ELEVATED_FLOW", "P90")]
    [InlineData(20, "HIGH_FLOW", "P95")]
    [InlineData(30, "EXTREME_FLOW_SIGNAL", "P99")]
    [InlineData(35, "EXTREME_FLOW_SIGNAL", "P99")]
    public void EnrichedSignalExplainsThreshold(double value, string expected, string? threshold)
    {
        var risk = FlowRiskEngine.Assess(value, "glofas_v4", "cell", Reference());
        Assert.Equal(expected, risk.FlowSignal);
        Assert.Equal(threshold, risk.ExceededThreshold);
        Assert.Equal(value / 20, risk.DischargeToP95Ratio);
        Assert.False(risk.IsOfficialWarning);
    }

    [Fact]
    public void MissingOrInvalidReferencesDoNotInventThresholds()
    {
        Assert.Equal("UNKNOWN", FlowRiskEngine.Assess(99, "glofas_v4", "cell", null).FlowSignal);
        Assert.Equal("UNKNOWN", FlowRiskEngine.Assess(99, "glofas_v4", "cell",
            Reference() with { P95M3s = double.NaN }).FlowSignal);
        var partial = FlowRiskEngine.Assess(99, "glofas_v4", "cell", Reference() with { P99M3s = null });
        Assert.Equal("HIGH_FLOW", partial.FlowSignal);
        Assert.Null(partial.HistoricalPercentileThresholds.P99M3s);
        Assert.Equal("UNKNOWN", FlowRiskEngine.Assess(1, "glofas_v4", "cell",
            Reference() with { P90M3s = null }).FlowSignal);
    }

    [Theory]
    [InlineData("RISING", 0, 100, 200, 300)]
    [InlineData("FALLING", 300, 200, 100, 0)]
    [InlineData("STABLE", 100, 103, 96, 100)]
    [InlineData("FLUCTUATING", 100, 200, 40, 200)]
    [InlineData("FLUCTUATING", 100, 200, 200, 200)]
    public void TrendUsesMultipleDays(string expected, double a, double b, double c, double d)
    {
        Assert.Equal(expected, ForecastTrendAnalyzer.Trend(Days(a, b, c, d), new()));
        Assert.Null(ForecastTrendAnalyzer.Change(0, 10, 0).ChangePercent);
    }

    [Fact]
    public void CountsFirstDateAndLongestSequenceIncludingThresholdTies()
    {
        var days = Days(0, 20, 25, 0, 35, 40, 30, 4);
        var result = ForecastTrendAnalyzer.Count(days, 20);
        Assert.Equal(days[1].TargetDateUtc, result.FirstDateUtc);
        Assert.Equal(5, result.DayCount);
        Assert.Equal(3, result.LongestConsecutiveDays);
        Assert.Null(ForecastTrendAnalyzer.Count(days, null).DayCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnrichedDtoKeepsLegacySignalsAndReportsEitherPeakBoundary(bool descending)
    {
        using var fixture = new ForecastFixture();
        fixture.Provider.Failure = descending ? "descending" : "ensemble";
        var forecast = await fixture.Service.GetAsync("nong_son", default);
        Assert.Equal(forecast.Predictions[descending ? 0 : 7].TargetDateUtc, forecast.Summary!.PeakDateUtc);
        Assert.Equal(descending ? "FALLING" : "RISING", forecast.Summary.Trend);
        Assert.Equal("BELOW_P90", forecast.Predictions[descending ? 7 : 0].FlowSignal);
        Assert.Equal("NORMAL_FLOW", forecast.DailyForecasts![descending ? 7 : 0].FlowSignal);
        Assert.Null(forecast.DailyForecasts[0].ChangeFromPreviousDay);
        Assert.Null(forecast.DailyForecasts[7].ChangeToNextDay);
        Assert.Equal(descending ? null : 20, forecast.DailyForecasts[0].Ensemble?.InterquartileWidthM3s);
        Assert.Equal(descending ? "PARTIAL" : "VALID", forecast.DataQuality!.Status);
        Assert.False(forecast.IsOfficialFloodWarning);
        Assert.Null(forecast.OfficialAlertLevel);
        var other = await fixture.Service.GetAsync("thanh_my", default);
        var i = descending ? 3 : 4;
        Assert.Equal(500, forecast.DailyForecasts[i].DischargeM3s);
        Assert.Equal("NORMAL_FLOW", forecast.DailyForecasts[i].FlowSignal);
        Assert.Equal("HIGH_FLOW", other.DailyForecasts![i].FlowSignal);
    }

    [Fact]
    public async Task RevisionsUseExactTargetFromCompatibleSavedSnapshots()
    {
        using var fixture = new ForecastFixture();
        fixture.Provider.FixedRun = fixture.Clock.UtcNow.AddDays(-1).ToUnixTimeSeconds();
        var first = await fixture.Service.GetAsync("nong_son", default);
        fixture.Clock.UtcNow = fixture.Clock.UtcNow.AddHours(24);
        fixture.Provider.DischargeOffset = 100;
        var second = await fixture.Service.GetAsync("nong_son", default);
        // Today's D0 uses yesterday's D1, which has the same target date.
        var revision = second.DailyForecasts![0].Revision!;
        Assert.Equal(first.Predictions[1].DischargeM3s, revision.PreviousForecastDischargeM3s);
        Assert.Equal(80, revision.RevisionM3s);
        Assert.Equal("SAME_PROVIDER_RUN_METADATA", revision.ProviderRunRelation);
        Assert.Null(second.DailyForecasts[7].Revision);
        var day = second.Predictions[0];
        Assert.Null(ForecastRevisionAnalyzer.Compare(second, day, [first with { ModelVersion = "glofas_v5" }]));
        Assert.Null(ForecastRevisionAnalyzer.Compare(second, day, [first with { Grid = first.Grid with { Id = "other" } }]));
        Assert.Null(ForecastRevisionAnalyzer.Compare(second, day, [first with { DischargeUnit = "other" }]));
    }

    [Fact]
    public async Task CacheExpirySupportsBoundedStaleFallbackInMemoryAndAfterRestart()
    {
        using var fixture = new ForecastFixture();
        var fresh = await fixture.Service.GetAsync("nong_son", default);
        fixture.Clock.UtcNow = fixture.Clock.UtcNow.AddMinutes(16);
        fixture.Provider.Failure = "429";
        var stale = await fixture.Service.GetAsync("nong_son", default);
        Assert.Equal(fresh.SnapshotId, stale.SnapshotId);
        Assert.Equal(fresh.FetchedAt, stale.FetchedAt);
        Assert.Equal("STALE", stale.Summary!.DataQualityStatus);
        Assert.Equal("VERIFIED", stale.DataQuality!.GridVerificationStatus);
        Assert.Equal("SAVED_GLOFAS_SNAPSHOT", stale.DataQuality.FallbackSource);
        Assert.True(stale.DataQuality.IsStale);

        using var coldCache = new MemoryCache(new MemoryCacheOptions());
        var restarted = new DirectFlowForecastService(new Factory(fixture.Provider), fixture.Clock,
            coldCache, new FlowForecastSnapshotStore(fixture.SnapshotRoot), NullLogger<DirectFlowForecastService>.Instance);
        Assert.Equal(fresh.SnapshotId, (await restarted.GetAsync("nong_son", default)).SnapshotId);
        fixture.Clock.UtcNow = fixture.Clock.UtcNow.AddHours(6);
        var error = await Assert.ThrowsAsync<FlowForecastUnavailableException>(
            () => restarted.GetAsync("nong_son", default));
        Assert.Equal("UNAVAILABLE", error.DataQuality.Status);
        Assert.Single(Directory.EnumerateFiles(fixture.SnapshotRoot, "*.json", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task GridMismatchAndIncompleteDataHaveSeparateQualityStatus()
    {
        using var grid = new ForecastFixture { Provider = { Failure = "grid" } };
        var error = await Assert.ThrowsAsync<FlowForecastUnavailableException>(
            () => grid.Service.GetAsync("nong_son", default));
        Assert.Equal("UNVERIFIED", error.DataQuality.GridVerificationStatus);
        Assert.Equal("UNKNOWN", error.DataQuality.FreshnessStatus);
        using var partial = new ForecastFixture { Provider = { Failure = "length" } };
        error = await Assert.ThrowsAsync<FlowForecastUnavailableException>(
            () => partial.Service.GetAsync("nong_son", default));
        Assert.Equal("UNAVAILABLE", error.DataQuality.Status);
    }

    private static FlowRiskReference Reference() => new("glofas_v4", "consolidated_v4", "cell",
        new DateOnly(1997, 1, 1), new DateOnly(2012, 12, 31), "linear", "test", 10, 20, 30);

    private static FlowForecastDay[] Days(params double[] values) => values.Select((q, i)
        => new FlowForecastDay(new DateOnly(2026, 11, 29).AddDays(i), i, q, "BELOW_P90", null)).ToArray();


    [Fact]
    public void RegistryAcceptsNewCodeAndRejectsUnverifiedOrMismatchedActiveHistory()
    {
        var original = ForecastLocationRegistry.Default.FindLocation("nong_son")!;
        var alias = original with { Code = "nong_son_alias", Name = "Alias for test" };
        Assert.Equal("nong_son_alias", WithLocation(alias).FindLocation(alias.Code)?.Code);
        Assert.Throws<InvalidDataException>(() => WithLocation(alias with { GridVerificationStatus = "UNVERIFIED" }));
        Assert.Throws<InvalidDataException>(() => WithLocation(alias with { Reference = null }));
        Assert.Throws<InvalidDataException>(() => WithLocation(alias with
        {
            Reference = alias.Reference! with { ForecastModelVersion = "glofas_v5" }
        }));
        Assert.Throws<InvalidDataException>(() => WithLocation(alias with
        {
            Reference = alias.Reference! with { SampleCount = 3000 }
        }));
    }

    [Fact]
    public async Task AliasesShareOneProviderFetchWithIndependentMetadataAndSnapshots()
    {
        var original = ForecastLocationRegistry.Default.FindLocation("nong_son")!;
        var alias = original with { Code = "nong_son_alias", Name = "Alias for test" };
        using var fixture = new ForecastFixture(WithLocation(alias));
        var pair = await Task.WhenAll(fixture.Service.GetAsync("nong_son", default),
            fixture.Service.GetAsync(alias.Code, default));
        Assert.Equal(1, fixture.Provider.FloodCalls);
        Assert.Equal(original.Grid!.Id, pair[1].Grid.Id);
        Assert.Equal("nong_son", pair[0].StationCode);
        Assert.Equal(alias.Code, pair[1].StationCode);
        Assert.Equal(alias.Name, pair[1].StationName);
        Assert.NotEqual(pair[0].SnapshotId, pair[1].SnapshotId);
        Assert.True(Directory.Exists(Path.Combine(fixture.SnapshotRoot, "nong_son")));
        Assert.True(Directory.Exists(Path.Combine(fixture.SnapshotRoot, alias.Code)));
    }

    [Fact]
    public async Task InactiveLocationDoesNotFetchOrPublishRisk()
    {
        using var fixture = new ForecastFixture();
        var location = fixture.Service.FindLocation("kim_long")!;
        Assert.False(location.IsEnabled);
        Assert.Equal("THRESHOLD_UNAVAILABLE", location.ThresholdStatus);
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.GetAsync(location.Code, default));
        Assert.Equal(0, fixture.Provider.FloodCalls);
    }

    [Fact]
    public async Task FailureAndStaleFallbackRemainLocalAcrossBasins()
    {
        using var fixture = new ForecastFixture();
        var first = await fixture.Service.GetAsync("nong_son", default);
        await fixture.Service.GetAsync("son_tay", default);
        fixture.Clock.UtcNow = fixture.Clock.UtcNow.AddMinutes(16);
        fixture.Provider.FailedLongitude = "108.025";
        var failed = await fixture.Service.GetAsync("nong_son", default);
        var good = await fixture.Service.GetAsync("son_tay", default);
        Assert.Equal(first.SnapshotId, failed.SnapshotId);
        Assert.True(failed.DataQuality!.IsStale);
        Assert.False(good.DataQuality!.IsStale);
        Assert.Equal("song_hong", good.BasinCode);
        Assert.Equal("glofas_v4:21.175:105.525", good.Grid.Id);
        using var snapshot = JsonDocument.Parse(await File.ReadAllBytesAsync(Directory
            .EnumerateFiles(Path.Combine(fixture.SnapshotRoot, "son_tay"), good.SnapshotId + ".json",
                SearchOption.AllDirectories).Single()));
        Assert.Equal("son_tay", snapshot.RootElement.GetProperty("forecastLocationId").GetString());
        Assert.Equal(good.Grid.Id, snapshot.RootElement.GetProperty("providerGridIdentifier").GetString());
        Assert.Equal(good.ModelVersion, snapshot.RootElement.GetProperty("providerModelVersion").GetString());
    }

    private static ForecastLocationRegistry WithLocation(ForecastLocation location)
    {
        var baseline = ForecastLocationRegistry.Default;
        using var input = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new
        {
            baseline.Basins, Locations = baseline.Locations.Append(location), AreaAssociations = baseline.Areas
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        return ForecastLocationRegistry.Load(input);
    }


    private sealed class ForecastFixture : IDisposable
    {
        private readonly MemoryCache cache = new(new MemoryCacheOptions());

        public ForecastFixture(ForecastLocationRegistry? registry = null, DirectFlowOptions? options = null)
        {
            Provider = new FakeProvider(Clock);
            Service = new DirectFlowForecastService(new Factory(Provider), Clock, cache,
                new FlowForecastSnapshotStore(SnapshotRoot), NullLogger<DirectFlowForecastService>.Instance,
                options is null ? null : Microsoft.Extensions.Options.Options.Create(options), registry);
        }

        public MutableClock Clock { get; } = new();
        public string SnapshotRoot { get; } = Directory.CreateTempSubdirectory("floodai-direct-test-").FullName;
        public FakeProvider Provider { get; }
        public DirectFlowForecastService Service { get; }

        public void Dispose()
        {
            cache.Dispose();
            Provider.Dispose();
            Directory.Delete(SnapshotRoot, recursive: true);
        }
    }

    private sealed class MutableClock : TimeProvider
    {
        public DateTimeOffset UtcNow = new(2026, 11, 29, 0, 30, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            Assert.Equal(DirectFlowForecastService.ClientName, name);
            return new HttpClient(handler, disposeHandler: false) { BaseAddress = new Uri("https://provider.test/") };
        }
    }

    private sealed class FakeProvider(MutableClock clock) : HttpMessageHandler
    {
        private int metaCalls;
        public string? Failure { get; set; }
        public long? FixedRun { get; set; }
        public double DischargeOffset { get; set; }
        public string? FailedLongitude { get; set; }
        public int FloodCalls { get; private set; }
        public Uri? LastRequest { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath != "/v1/flood")
            {
                metaCalls++;
                if (Failure == "missing-metadata") return new HttpResponseMessage(HttpStatusCode.NotFound);
                var now = clock.UtcNow.ToUnixTimeSeconds();
                var available = Failure switch
                {
                    "changed-metadata" => now - 100 + metaCalls,
                    "future-metadata" => now + 100,
                    _ => now - 100
                };
                return Json(JsonSerializer.Serialize(new
                {
                    last_run_initialisation_time = FixedRun ?? now - 3600,
                    last_run_availability_time = available,
                    last_run_modification_time = available
                }));
            }

            FloodCalls++;
            LastRequest = request.RequestUri;
            await Task.Yield();
            if (Failure == "429") return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            if (Failure == "timeout") throw new TaskCanceledException();
            if (Failure == "malformed") return Json("[");
            var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
            if (FailedLongitude is not null && query["longitude"] == FailedLongitude)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            var longitude = double.Parse(query["longitude"].ToString(), System.Globalization.CultureInfo.InvariantCulture);
            var latitude = double.Parse(query["latitude"].ToString(), System.Globalization.CultureInfo.InvariantCulture);
            var dates = Enumerable.Range(0, 8).Select(i =>
                clock.UtcNow.AddDays(i).ToString("yyyy-MM-dd")).ToArray();
            if (Failure == "date") dates[2] = dates[1];
            double?[] values = [0, 20, 100, 200, 500, 800, 1000, 1500];
            if (Failure == "descending") Array.Reverse(values);
            values = values.Select(value => value + DischargeOffset).ToArray();
            if (Failure == "length") values = values[..7];
            if (Failure == "negative") values[1] = -1;
            if (Failure == "null") values[1] = null;
            var payload = new JsonObject
            {
                ["latitude"] = Failure == "grid" ? latitude + .05 : latitude,
                ["longitude"] = longitude,
                ["utc_offset_seconds"] = Failure == "timezone" ? 7 * 3600 : 0,
                ["daily_units"] = new JsonObject { ["river_discharge"] = Failure == "unit" ? "ft3/s" : "m³/s" },
                ["daily"] = new JsonObject
                {
                    ["time"] = JsonSerializer.SerializeToNode(dates),
                    ["river_discharge"] = JsonSerializer.SerializeToNode(values)
                }
            };
            if (Failure == "extreme-ensemble")
            {
                foreach (var (name, value) in new[] { ("river_discharge_p25", 10), ("river_discharge_p75", 1) })
                {
                    payload["daily_units"]![name] = "m³/s";
                    payload["daily"]![name] = JsonSerializer.SerializeToNode(Enumerable.Repeat(value, 8));
                }
            }
            if (Failure == "ensemble")
            {
                foreach (var (name, value) in new[] { ("river_discharge_mean", 22), ("river_discharge_median", 20),
                    ("river_discharge_p25", 10), ("river_discharge_p75", 30) })
                {
                    payload["daily_units"]![name] = "m³/s";
                    payload["daily"]![name] = JsonSerializer.SerializeToNode(Enumerable.Repeat(value, 8));
                }
            }
            if (Failure == "infinite")
            {
                payload["daily"]!["river_discharge"]![1] = JsonNode.Parse("1e999");
            }
            return Json(payload.ToJsonString());
        }

        private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(content, System.Text.Encoding.UTF8, "application/json")
        };
    }
}

