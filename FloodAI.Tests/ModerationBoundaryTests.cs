using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using FloodAI.Business.Moderation;
using FloodAI.Business.Weather;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FloodAI.Tests;

/// <summary>Giá trị biên: đúng tại, ngay dưới và ngay trên từng ngưỡng của logic đối chiếu và client AI.</summary>
public sealed class ModerationBoundaryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 9, 0, 0, TimeSpan.FromHours(7));
    private static readonly DateTimeOffset DayStart = new(2026, 12, 18, 0, 0, 0, TimeSpan.FromHours(7));
    private const string RainClaim = "Mưa rất to từ sáng đến giờ";

    /// <summary>48 giờ từ 00:00 ngày 18/12. Chỉ số 8 là 08:00 (= Now - 1h, được tính), 7 là 07:00 (loại);
    /// chỉ số 32 là 08:00 hôm sau (= Now + 23h, được tính), 33 là 09:00 hôm sau (= Now + 24h, loại).</summary>
    private static WeatherForecast Forecast(double? todayMm, params (int Hour, double? Mm)[] spikes)
    {
        var hours = Enumerable.Range(0, 48).Select(i =>
            new HourlyWeatherForecast(DayStart.AddHours(i), 25, 80, spikes.Where(s => s.Hour == i).Select(s => s.Mm).FirstOrDefault() ?? 0,
                50, 10, 0)).ToList();
        var days = new[] { new DailyWeatherForecast(new DateOnly(2026, 12, 18), 22, 28, todayMm, 40, 0) };
        return new(1, "Đà Nẵng", 16, 108, "Open-Meteo", "x", "WEATHER_PROVIDER", "Asia/Bangkok", Now, hours, days);
    }

    private static CurrentWeather? Current(double? mm) => mm is null ? null :
        new(1, "Đà Nẵng", 16, 108, "Open-Meteo", "x", "WEATHER_PROVIDER", "Asia/Bangkok", Now, Now, 900, 25, 27, 80, mm, 10, 90, 0, true);

    private static string Status(WeatherForecast f, double? current = 0, string text = RainClaim) =>
        ClaimDataCrossCheck.Evaluate(text, f, Current(current), Now).Status;

    // ---- Ngưỡng "mưa lớn" ----
    [Theory]
    [InlineData(29.99, ClaimDataCrossCheck.Inconclusive)]
    [InlineData(30.0, ClaimDataCrossCheck.Supported)]
    [InlineData(30.01, ClaimDataCrossCheck.Supported)]
    public void HeavyDayThresholdIsInclusiveAt30mm(double today, string expected) =>
        Assert.Equal(expected, Status(Forecast(today)));

    [Theory]
    [InlineData(9.99, ClaimDataCrossCheck.Inconclusive)]
    [InlineData(10.0, ClaimDataCrossCheck.Supported)]
    public void HeavyHourThresholdIsInclusiveAt10mm(double hourMm, string expected) =>
        Assert.Equal(expected, Status(Forecast(12, (10, hourMm))));

    [Theory]
    [InlineData(9.99, ClaimDataCrossCheck.Inconclusive)]
    [InlineData(10.0, ClaimDataCrossCheck.Supported)]
    public void HeavyCurrentThresholdIsInclusiveAt10mmPerHour(double current, string expected) =>
        Assert.Equal(expected, Status(Forecast(12), current));

    // ---- Ngưỡng "gần như không mưa" ----
    [Fact]
    public void CompletelyDryDataContradictsARainClaim() => Assert.Equal(ClaimDataCrossCheck.NotSupported, Status(Forecast(0)));

    [Theory]
    [InlineData(4.99, ClaimDataCrossCheck.NotSupported)]
    [InlineData(5.0, ClaimDataCrossCheck.Inconclusive)]
    public void DryDayThresholdIsExclusiveAt5mm(double today, string expected) => Assert.Equal(expected, Status(Forecast(today)));

    [Theory]
    [InlineData(0.49, ClaimDataCrossCheck.NotSupported)]
    [InlineData(0.5, ClaimDataCrossCheck.Inconclusive)]
    public void DryCurrentThresholdIsExclusiveAt05mm(double current, string expected) =>
        Assert.Equal(expected, Status(Forecast(0), current));

    [Fact]
    public void Next24hSumBelow10mmIsStillDry() => Assert.Equal(ClaimDataCrossCheck.NotSupported, Status(Forecast(0, (10, 9.99))));

    [Fact]
    public void Next24hSumOfExactly10mmIsNotDry() =>
        Assert.Equal(ClaimDataCrossCheck.Inconclusive, Status(Forecast(0, (10, 5), (11, 5))));

    [Fact]
    public void MissingCurrentWeatherDoesNotBlockADryVerdict() =>
        Assert.Equal(ClaimDataCrossCheck.NotSupported, Status(Forecast(0), current: null));

    // ---- Biên cửa sổ 24 giờ: [Now-1h, Now+24h) ----
    [Fact]
    public void HourAtNowMinus1hIsInsideTheWindow() =>
        Assert.Equal(ClaimDataCrossCheck.Inconclusive, Status(Forecast(0, (8, 6), (9, 4))));

    [Fact]
    public void HourAtNowMinus2hIsOutsideTheWindowSoTheSumStaysBelow10() =>
        Assert.Equal(ClaimDataCrossCheck.NotSupported, Status(Forecast(0, (7, 6), (9, 4))));

    [Fact]
    public void HourAtNowPlus23hIsInsideTheWindow() =>
        Assert.Equal(ClaimDataCrossCheck.Inconclusive, Status(Forecast(0, (32, 6), (9, 4))));

    [Fact]
    public void HourAtNowPlus24hIsOutsideTheWindow() =>
        Assert.Equal(ClaimDataCrossCheck.NotSupported, Status(Forecast(0, (33, 6), (9, 4))));

    [Fact]
    public void AnIntenseHourOutsideTheWindowAfterNowPlus24hIsIgnoredEntirely() =>
        Assert.Equal(ClaimDataCrossCheck.NotSupported, Status(Forecast(0, (33, 50))));

    // ---- Dữ liệu thiếu hoặc rỗng ----
    [Fact]
    public void EmptyHourlyAndDailyListsAreInconclusiveWithoutThrowing()
    {
        var empty = Forecast(0) with { Hourly = [], Daily = [] };
        Assert.Equal(ClaimDataCrossCheck.Inconclusive, ClaimDataCrossCheck.Evaluate(RainClaim, empty, null, Now).Status);
    }

    [Fact]
    public void NullTodayTotalNeverProducesADryVerdict() =>
        Assert.Equal(ClaimDataCrossCheck.Inconclusive, Status(Forecast(null)));

    [Fact]
    public void NullHourlyValuesAreTreatedAsZeroInTheSum() =>
        Assert.Equal(ClaimDataCrossCheck.NotSupported, Status(Forecast(0, (10, null), (11, null))));

    // ---- Biên văn bản ----
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \t\n")]
    public void EmptyOrWhitespaceTextHasNoClaim(string? text) =>
        Assert.Equal(ClaimDataCrossCheck.NoClaim, ClaimDataCrossCheck.Evaluate(text, Forecast(0), Current(0), Now).Status);

    [Theory]
    [InlineData("không mưa lớn gì cả", ClaimDataCrossCheck.NoClaim)]
    [InlineData("Mưa lớn", ClaimDataCrossCheck.NotSupported)]
    [InlineData("MƯA LỚN", ClaimDataCrossCheck.NotSupported)]
    [InlineData("mua lon", ClaimDataCrossCheck.NotSupported)]
    public void NegationAndCasingAndDiacriticsAtTheClaimBoundary(string text, string expected) =>
        Assert.Equal(expected, ClaimDataCrossCheck.Evaluate(text, Forecast(0), Current(0), Now).Status);

    [Fact]
    public void EvidenceUsesVietnameseDecimalCommaAndMarksMissingValues()
    {
        var result = ClaimDataCrossCheck.Evaluate(RainClaim, Forecast(0.5), Current(null), Now);
        Assert.Contains("0,5 mm", result.Evidence[0]);
        Assert.Contains("không có", result.Evidence[3]);
    }

    // ---- Client AI: biên độ dài 10000 ----
    private static (ContentModerationClient Client, List<string> Bodies) CreateRecorder(string response)
    {
        var bodies = new List<string>();
        var handler = new RecordingHandler(bodies, response);
        return (new ContentModerationClient(new HttpClient(handler) { BaseAddress = new Uri("http://ai.test/") },
            NullLogger<ContentModerationClient>.Instance), bodies);
    }

    private sealed class RecordingHandler(List<string> bodies, string response) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }

    private const string OkResponse = """{"suggestion":"LIKELY_OK","scores":{"toxic":0,"abusive":0,"spam":0},"reasons":[],"model_version":"v1"}""";

    private static int SentTextLength(string body) => JsonDocument.Parse(body).RootElement.GetProperty("text").GetString()!.Length;

    [Theory]
    [InlineData(1, 1)]
    [InlineData(9999, 9999)]
    [InlineData(10000, 10000)]
    [InlineData(10001, 10000)]
    [InlineData(50000, 10000)]
    public async Task TextLengthIsCappedAt10000CharactersExactly(int length, int expectedSent)
    {
        var (client, bodies) = CreateRecorder(OkResponse);
        await client.AssessAsync(new string('a', length), default);
        Assert.Equal(expectedSent, SentTextLength(bodies.Single()));
    }

    [Theory]
    [InlineData(9998)] // cặp thay thế (emoji) nằm vắt ngang vị trí cắt
    [InlineData(9999)]
    [InlineData(10000)]
    public async Task AnEmojiStraddlingTheCutDoesNotBreakTheRequest(int prefix)
    {
        var (client, bodies) = CreateRecorder(OkResponse);
        var text = new string('a', prefix) + "😀😀😀";
        var result = await client.AssessAsync(text, default);
        Assert.NotNull(result);
        var sent = JsonDocument.Parse(bodies.Single()).RootElement.GetProperty("text").GetString()!;
        Assert.True(sent.Length <= 10000);
        Assert.False(char.IsHighSurrogate(sent[^1]), "Không được để lại một nửa cặp thay thế ở cuối.");
    }

    // ---- Biên VerificationPolicy ----
    [Theory]
    [InlineData("", "LOW")]
    [InlineData("low", "LOW")]
    [InlineData("Medium", "LOW")] // phân biệt hoa thường: giá trị lạ coi như LOW
    public void UnknownOrMisCasedRumorLevelsAreTreatedAsLow(string rumor, string expected) =>
        Assert.Equal(expected, VerificationPolicy.Combine(rumor, ClaimDataCrossCheck.Supported));

    [Theory]
    [InlineData("HIGH", 0)]
    [InlineData("MEDIUM", 1)]
    [InlineData("LOW", 2)]
    [InlineData("", 2)]
    [InlineData("anything", 2)]
    public void PriorityOrdersHighBeforeMediumBeforeLow(string level, int expected) =>
        Assert.Equal(expected, VerificationPolicy.Priority(level));

    [Theory]
    [InlineData("LIKELY_OK", 2)]
    [InlineData("REVIEW", 1)]
    [InlineData("REVIEW_HIGH", 0)]
    [InlineData("SOMETHING_ELSE", 2)]
    public void AssessmentPriorityMapsSuggestion(string suggestion, int expected) =>
        Assert.Equal(expected, new ContentAssessment(suggestion, new Dictionary<string, double>(), [], "v").Priority);
}
