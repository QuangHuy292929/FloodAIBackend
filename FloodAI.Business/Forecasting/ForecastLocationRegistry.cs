using System.Text.Json;
using System.Text.RegularExpressions;

namespace FloodAI.Business.Forecasting;

public sealed record ForecastBranch(string Code, string Name);
public sealed record ForecastBasin(string Code, string Name, string Description, string CountryCode,
    IReadOnlyList<ForecastBranch> Branches)
{
    public string Status { get; init; } = "CANDIDATE";
    public int SupportedLocationCount { get; init; }
    public string ForecastAvailability => SupportedLocationCount > 0 ? "AVAILABLE" : "NOT_SUPPORTED";
}
public sealed record AreaBasinLink(string AreaCode, string BasinCode, string AssociationType,
    string MappingSource, string VerificationStatus);
public sealed record ForecastLocation(string Code, string Name, string BasinCode, string RiverBranchCode,
    string? ReferenceStationName, double? RequestedLatitude, double? RequestedLongitude,
    string Provider, string ModelVersion, string Status, string GridVerificationStatus,
    IReadOnlyList<string> VerificationEvidence, FlowGrid? Grid, FlowRiskReference? Reference)
{
    public const string DirectFlowCapability = "GLOFAS_DIRECT";
    public IReadOnlyList<string> Capabilities { get; init; } = [DirectFlowCapability];
    public bool IsEnabled => Status == "ACTIVE";
    public bool SupportsDirectFlow => IsEnabled && Capabilities.Contains(DirectFlowCapability, StringComparer.Ordinal);
    public IReadOnlyList<string> AvailableCapabilities => SupportsDirectFlow ? [DirectFlowCapability] : [];
    public string ThresholdStatus => Reference is null ? "THRESHOLD_UNAVAILABLE" : "AVAILABLE";
    internal FlowGrid VerifiedGrid => Grid ?? throw new InvalidOperationException("Forecast location has no grid.");
}

public sealed class ForecastLocationRegistry
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Regex CodePattern = new("^[a-z0-9]+(?:_[a-z0-9]+)*$", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Statuses =
        ["DRAFT", "PROBING", "PENDING_VERIFICATION", "ACTIVE", "UNSUPPORTED", "DISABLED"];
    private static readonly HashSet<string> GridStatuses = ["VERIFIED", "UNVERIFIED"];
    private readonly IReadOnlyDictionary<string, ForecastLocation> locations;
    private readonly IReadOnlyDictionary<string, ForecastBasin> basins;

    private ForecastLocationRegistry(RegistryDocument data)
    {
        basins = data.Basins.ToDictionary(x => x.Code, StringComparer.Ordinal);
        locations = data.Locations.Select(item => item with
        {
            Grid = item.Grid is { } grid ? grid with { Verified = item.GridVerificationStatus == "VERIFIED" } : null
        }).ToDictionary(x => x.Code, StringComparer.Ordinal);
        Areas = data.AreaAssociations;
        foreach (var basin in basins.Values)
        {
            if (!ValidCode(basin.Code) || basin.Code.Length > 64 || basin.Status is not ("ACTIVE" or "CANDIDATE") || basin.Branches.Select(b => b.Code).Distinct().Count() != basin.Branches.Count
                || basin.Branches.Any(b => !ValidCode(b.Code)))
                throw new InvalidDataException($"Invalid basin or branch identifiers for {basin.Code}.");
        }
        foreach (var item in locations.Values)
        {
            if (!ValidCode(item.Code) || item.Code.Length > 64 || !Statuses.Contains(item.Status)
                || item.Capabilities is null || item.Capabilities.Any(code => string.IsNullOrWhiteSpace(code)
                    || code.Length > 64 || !ValidCode(code.ToLowerInvariant()) || code != code.ToUpperInvariant())
                || item.Capabilities.Distinct(StringComparer.Ordinal).Count() != item.Capabilities.Count
                || !GridStatuses.Contains(item.GridVerificationStatus) || !basins.TryGetValue(item.BasinCode, out var basin)
                || !basin.Branches.Any(b => b.Code == item.RiverBranchCode)
                || !CheckCoordinates(item.RequestedLatitude, item.RequestedLongitude, item.IsEnabled))
                throw new InvalidDataException($"Invalid location {item.Code}.");
            if (item.Reference is not null && (item.Grid is not { } referenceGrid || !ValidReference(item, referenceGrid)))
                throw new InvalidDataException($"Location {item.Code} has an incompatible historical reference.");
            if (item.SupportsDirectFlow && (item.GridVerificationStatus != "VERIFIED" || item.Grid is not { } grid
                || item.Provider != GlofasDataProvider.Source || item.ModelVersion != GlofasDataProvider.ModelVersion
                || !item.VerificationEvidence.Any(link => Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme == "https")
                || !CheckCoordinates(grid.Latitude, grid.Longitude, true) || !double.IsFinite(grid.UpstreamAreaKm2)
                || grid.UpstreamAreaKm2 <= 0 || grid.Id != GridId(item.ModelVersion, grid.Latitude, grid.Longitude)
                || !ValidReference(item, grid)))
                throw new InvalidDataException($"Active location {item.Code} lacks verified grid or history.");
        }
        var uniqueGrid = locations.Values.Where(l => l.SupportsDirectFlow).GroupBy(l => l.Grid!.Id);
        if (uniqueGrid.Any(group => group.Any(item => item.Grid!.Latitude != group.First().Grid!.Latitude
                || item.Grid.Longitude != group.First().Grid!.Longitude)))
            throw new InvalidDataException("Aliases for one grid must use identical coordinates.");
        if (Areas.GroupBy(link => (link.AreaCode, link.BasinCode)).Any(group => group.Count() > 1))
            throw new InvalidDataException("Duplicate area to basin association.");
        foreach (var link in Areas)
        {
            if (!ValidCode(link.AreaCode) || !basins.ContainsKey(link.BasinCode)
                || link.VerificationStatus != "VERIFIED" || string.IsNullOrWhiteSpace(link.MappingSource))
                throw new InvalidDataException($"Invalid area association for {link.AreaCode}.");
        }
    }

    public static ForecastLocationRegistry Default { get; } = LoadDefault();
    public IReadOnlyCollection<ForecastBasin> Basins => basins.Values.ToArray();
    public IReadOnlyCollection<ForecastLocation> Locations => locations.Values.ToArray();
    public IReadOnlyList<AreaBasinLink> Areas { get; }

    public ForecastBasin? FindBasin(string code) => basins.GetValueOrDefault(code);
    public ForecastLocation? FindLocation(string code) => locations.GetValueOrDefault(code);
    public static bool ValidCode(string code) => CodePattern.IsMatch(code);

    public static ForecastLocationRegistry Load(Stream stream) =>
        new(JsonSerializer.Deserialize<RegistryDocument>(stream, JsonOptions)
            ?? throw new InvalidDataException("Empty forecast registry."));

    private static ForecastLocationRegistry LoadDefault()
    {
        using var stream = typeof(ForecastLocationRegistry).Assembly.GetManifestResourceStream("FloodAI.FlowRegistry")
            ?? throw new InvalidDataException("Forecast registry resource missing.");
        return Load(stream);
    }

    private static string GridId(string version, double latitude, double longitude) =>
        FormattableString.Invariant($"{version}:{latitude:F3}:{longitude:F3}");

    private static bool CheckCoordinates(double? lat, double? lon, bool required) =>
        (!required && lat is null && lon is null) || (lat is >= -90 and <= 90 && lon is >= -180 and <= 180);

    private static bool ValidReference(ForecastLocation item, FlowGrid grid) =>
        item.Reference is { P90M3s: double p90, P95M3s: double p95, P99M3s: double p99 } reference
        && reference.ForecastModelVersion == item.ModelVersion && reference.GridId == grid.Id
        && reference.HistoryProduct == GlofasDataProvider.HistoryProduct
        && reference.Method == "EMPIRICAL_DAILY_QUANTILE_LINEAR"
        && reference.SampleCount >= 3650
        && reference.SampleCount == reference.EndDate.DayNumber - reference.StartDate.DayNumber + 1
        && reference.HistorySha256 is { Length: 64 } hash && hash.All(Uri.IsHexDigit)
        && reference.VerifiedAt is not null
        && p90 >= 0 && p90 <= p95 && p95 <= p99 && double.IsFinite(p99);

    private sealed record RegistryDocument(IReadOnlyList<ForecastBasin> Basins,
        IReadOnlyList<ForecastLocation> Locations, IReadOnlyList<AreaBasinLink> AreaAssociations);
}

