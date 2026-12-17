using System.Text.Json;
using System.Security.Cryptography;

namespace FloodAI.Business.Forecasting;

public sealed class FlowForecastSnapshotStore(string root)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal async Task<IReadOnlyList<DirectFlowForecast>> ReadRecentAsync(ForecastLocation station,
        DateTimeOffset before, CancellationToken cancellationToken)
    {
        var results = new List<DirectFlowForecast>();
        var date = DateOnly.FromDateTime(before.UtcDateTime);
        for (var offset = 0; offset <= 7; offset++)
        {
            var bucket = date.AddDays(-offset);
            var folder = Path.Combine(root, station.Code, bucket.ToString("yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture));
            try
            {
                if (!Directory.Exists(folder)) continue;
                foreach (var file in Directory.EnumerateFiles(folder, "*.json").OrderByDescending(path => path,
                    StringComparer.Ordinal))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var snapshot = await ReadAsync(file, station, bucket, before, cancellationToken);
                    if (snapshot is null) continue;
                    results.Add(snapshot);
                    break;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A missing archive bucket does not invalidate a current provider response.
            }
        }
        return results;
    }

    private static async Task<DirectFlowForecast?> ReadAsync(string path, ForecastLocation station,
        DateOnly bucket, DateTimeOffset before, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            if (stream.Length > 1024 * 1024) return null;
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = document.RootElement;
            if (root.GetProperty("formatVersion").GetInt32() != 1) return null;
            var snapshot = root.GetProperty("forecast").Deserialize<DirectFlowForecast>(Options);
            if (snapshot is null || snapshot.FetchedAt >= before || snapshot.StationCode != station.Code
                || DateOnly.FromDateTime(snapshot.FetchedAt.UtcDateTime) != bucket
                || snapshot.SnapshotId != Path.GetFileNameWithoutExtension(path)
                || snapshot.Grid?.Id != station.VerifiedGrid.Id || snapshot.ModelVersion != station.ModelVersion
                || !(Math.Abs(snapshot.Grid.Latitude - station.VerifiedGrid.Latitude) < .002)
                || !(Math.Abs(snapshot.Grid.Longitude - station.VerifiedGrid.Longitude) < .002)
                || !((snapshot.Source == station.Provider && snapshot.SourceProduct == GlofasDataProvider.ForecastProduct)
                    || (snapshot.Source == GlofasDataProvider.LisfloodSource && snapshot.SourceProduct == GlofasDataProvider.LisfloodProduct))
                || snapshot.DischargeUnit != "m3/s" || snapshot.DayBasis != "GMT_PROVIDER_DAILY_LABEL"
                || snapshot.Limitations is null
                || !ForecastDataQualityEvaluator.Complete(snapshot.Predictions, bucket)) return null;

            var raw = root.GetProperty("providerResponseBase64").GetBytesFromBase64();
            if (Convert.ToHexStringLower(SHA256.HashData(raw)) != root.GetProperty("sourceBodySha256").GetString())
                return null;
            using var provider = JsonDocument.Parse(raw);
            var predicted = DirectFlowForecastService.ReadPredictions(provider.RootElement, station, snapshot.FetchedAt);
            if (!predicted.Select(day => day.DischargeM3s).SequenceEqual(snapshot.Predictions.Select(day => day.DischargeM3s)))
                return null;
            return snapshot with { Grid = station.VerifiedGrid, FlowRiskReference = station.Reference!, Predictions = predicted };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            return null;
        }
    }

    public async Task SaveAsync(DirectFlowForecast forecast, Uri providerRequest, string sourceBodySha256,
        FlowSourceMetadata? before, FlowSourceMetadata? after, byte[] body, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(root, forecast.StationCode, $"{forecast.FetchedAt:yyyy-MM-dd}");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, forecast.SnapshotId + ".json");
        var pendingPath = path + ".part";
        var snapshot = new
        {
            formatVersion = 1,
            forecastLocationId = forecast.StationCode,
            snapshotPath = $"{forecast.StationCode}/{forecast.FetchedAt:yyyy-MM-dd}/{forecast.SnapshotId}.json",
            providerGridIdentifier = forecast.Grid.Id,
            providerModelVersion = forecast.ModelVersion,
            forecast,
            providerRequest,
            sourceBodySha256,
            providerMetadataBefore = before,
            providerMetadataAfter = after,
            providerResponseBase64 = body
        };
        try
        {
            await using (var stream = new FileStream(pendingPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, bufferSize: 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, snapshot, Options, cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(pendingPath, path);
        }
        finally
        {
            if (File.Exists(pendingPath)) File.Delete(pendingPath);
        }
    }
}
