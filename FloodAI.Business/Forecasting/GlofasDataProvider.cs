using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace FloodAI.Business.Forecasting;

public sealed class GlofasDataProvider(IHttpClientFactory clients, TimeProvider clock, IMemoryCache cache,
    IOptions<DirectFlowOptions>? configuration = null)
{
    public const string ClientName = "GloFasDirect";
    public const string Source = "OPEN_METEO_GLOFAS";
    public const string ModelVersion = "glofas_v4";
    public const string ForecastProduct = "forecast_v4";
    public const string EngineOpenMeteo = "OPEN_METEO";
    public const string EngineLisflood = "LISFLOOD";
    public const string LisfloodSource = "LISFLOOD_LOCAL";
    public const string LisfloodProduct = "lisflood_forecast";
    public const string HistoryProduct = "consolidated_v4";
    private const int ForecastDays = 8;
    private const string MetadataPath = "data/glofas_forecast_v4/static/meta.json";
    private readonly DirectFlowOptions options = configuration?.Value ?? new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> gates = new();
    private readonly SemaphoreSlim providerSlots = new(4);
    private sealed record RetryFailure(DateTimeOffset Until, Exception Error);

    internal async Task<GlofasResponse> GetAsync(ForecastLocation station, CancellationToken cancellationToken)
    {
        var grid = station.VerifiedGrid.Id;
        var gate = gates.GetOrAdd(grid, _ => new SemaphoreSlim(1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var now = clock.GetUtcNow();
            var window = DateOnly.FromDateTime(now.UtcDateTime);
            var key = (Source, station.ModelVersion, grid, window, ForecastDays);
            if (cache.TryGetValue<GlofasResponse>(key, out var cached) && cached is not null
                && now >= cached.FetchedAt && now - cached.FetchedAt <= options.FreshFor) return cached;
            var errorKey = (key, "retry");
            if (cache.TryGetValue<RetryFailure>(errorKey, out var failure) && failure is not null && now < failure.Until)
                throw new HttpRequestException("GloFAS grid retry cooldown.", failure.Error);

            await providerSlots.WaitAsync(cancellationToken);
            try
            {
                var result = await FetchAsync(station, cancellationToken);
                cache.Set(key, result, options.FreshFor);
                return result;
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested && error
                is JsonException or HttpRequestException or OperationCanceledException)
            {
                cache.Set(errorKey, new RetryFailure(clock.GetUtcNow() + options.RetryAfterFailure, error),
                    options.RetryAfterFailure);
                throw;
            }
            finally { providerSlots.Release(); }
        }
        finally { gate.Release(); }
    }

    private async Task<GlofasResponse> FetchAsync(ForecastLocation station, CancellationToken cancellationToken)
    {
        using var client = clients.CreateClient(ClientName);
        var before = await GetMetadataAsync(client, cancellationToken);
        var path = QueryHelpers.AddQueryString("v1/flood", new Dictionary<string, string?>
        {
            ["latitude"] = station.VerifiedGrid.Latitude.ToString(CultureInfo.InvariantCulture),
            ["longitude"] = station.VerifiedGrid.Longitude.ToString(CultureInfo.InvariantCulture),
            ["models"] = ForecastProduct,
            ["daily"] = "river_discharge,river_discharge_mean,river_discharge_median,river_discharge_p25,river_discharge_p75",
            ["timezone"] = "GMT",
            ["forecast_days"] = ForecastDays.ToString(CultureInfo.InvariantCulture),
            ["past_days"] = "0",
            ["cell_selection"] = "nearest"
        });
        var requestUri = new Uri(client.BaseAddress!, path);
        var body = await client.GetByteArrayAsync(requestUri, cancellationToken);
        var fetchedAt = clock.GetUtcNow();
        using var document = JsonDocument.Parse(body);
        _ = DirectFlowForecastService.ReadPredictions(document.RootElement, station, fetchedAt);
        var after = await GetMetadataAsync(client, cancellationToken);
        return new(requestUri, body, fetchedAt, before, after);
    }

    private static async Task<FlowSourceMetadata?> GetMetadataAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var data = await client.GetByteArrayAsync(MetadataPath, timeout.Token);
            using var document = JsonDocument.Parse(data);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !Timestamp(root, "last_run_initialisation_time", out var initialized)
                || !Timestamp(root, "last_run_availability_time", out var available)
                || !Timestamp(root, "last_run_modification_time", out var modified)
                || initialized > available || initialized > modified)
            {
                throw new JsonException("Provider metadata timestamps are absent or invalid.");
            }
            return new FlowSourceMetadata(initialized, available, modified);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested
            && error is HttpRequestException or JsonException or OperationCanceledException)
        {
            return null;
        }
    }

    private static bool Timestamp(JsonElement root, string key, out DateTimeOffset value)
    {
        value = default;
        if (!root.TryGetProperty(key, out var item) || item.ValueKind != JsonValueKind.Number
            || !item.TryGetInt64(out var seconds) || seconds is <= 0 or > 253402300799)
        {
            return false;
        }
        value = DateTimeOffset.FromUnixTimeSeconds(seconds);
        return true;
    }
}

public sealed record FlowSourceMetadata(DateTimeOffset InitializedAt, DateTimeOffset AvailableAt, DateTimeOffset ModifiedAt);
internal sealed record GlofasResponse(Uri RequestUri, byte[] Body, DateTimeOffset FetchedAt,
    FlowSourceMetadata? Before, FlowSourceMetadata? After);
