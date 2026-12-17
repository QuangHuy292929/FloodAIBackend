using System.Globalization;
using System.Net;
using System.Text;
using FloodAI.Business.Moderation;
using FloodAI.Business.Weather;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FloodAI.Tests;

/// <summary>Kiểm thử ngẫu nhiên có hạt giống cố định (chạy lại được): kiểm tra các tính chất phải luôn đúng,
/// không kiểm tra từng giá trị cụ thể.</summary>
public sealed class ModerationRandomTests
{
    private const int Seed = 20261218;
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 9, 0, 0, TimeSpan.FromHours(7));
    private static readonly DateTimeOffset DayStart = new(2026, 12, 18, 0, 0, 0, TimeSpan.FromHours(7));
    private static readonly string[] ValidStatuses =
        [ClaimDataCrossCheck.NoClaim, ClaimDataCrossCheck.Supported, ClaimDataCrossCheck.NotSupported, ClaimDataCrossCheck.Inconclusive];
    private static readonly string[] Fragments = ["mưa lớn", "mưa rất to", "ngập", "nước dâng", "nước đang rút", "lũ lụt", "không mưa",
        "Đà Nẵng", "ĐƯỜNG", "xin chào", "😀", "٣٤", "\u0301", "  ", "\n", "\u0000", "nuoc len", "MUA TO", "ơ", "ư", "ế"];

    private static string RandomText(Random rng)
    {
        var sb = new StringBuilder();
        for (var i = rng.Next(0, 12); i > 0; i--)
        {
            sb.Append(rng.Next(4) == 0 ? ((char)rng.Next(0x20, 0x250)).ToString() : Fragments[rng.Next(Fragments.Length)]);
            sb.Append(' ');
        }
        return sb.ToString();
    }

    private static double? RandomMm(Random rng) => rng.Next(8) switch
    {
        0 => null, 1 => -rng.NextDouble() * 5, 2 => 0, 3 => double.NaN, 4 => rng.NextDouble() * 1000, 5 => double.PositiveInfinity,
        _ => Math.Round(rng.NextDouble() * 60, 2)
    };

    private static WeatherForecast RandomForecast(Random rng)
    {
        var hours = Enumerable.Range(0, rng.Next(0, 60)).Select(i =>
            new HourlyWeatherForecast(DayStart.AddHours(i), 25, 80, RandomMm(rng), 50, 10, 0)).ToList();
        var days = Enumerable.Range(0, rng.Next(0, 3)).Select(i =>
            new DailyWeatherForecast(new DateOnly(2026, 12, 18).AddDays(i), 22, 28, RandomMm(rng), 40, 0)).ToList();
        return new(1, "x", 16, 108, "s", "u", "o", "z", Now, hours, days);
    }

    private static CurrentWeather? RandomCurrent(Random rng) => rng.Next(4) == 0 ? null :
        new(1, "x", 16, 108, "s", "u", "o", "z", Now, Now, 900, 25, 27, 80, RandomMm(rng), 10, 90, 0, true);

    [Fact]
    public void FoldIsIdempotentLowercaseAndHasNoCombiningMarks()
    {
        var rng = new Random(Seed);
        for (var i = 0; i < 1000; i++)
        {
            var text = RandomText(rng);
            var once = ClaimDataCrossCheck.Fold(text);
            Assert.Equal(once, ClaimDataCrossCheck.Fold(once));
            Assert.Equal(once, once.ToLowerInvariant());
            Assert.DoesNotContain(once, c => CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark);
        }
    }

    [Fact]
    public void EvaluateNeverThrowsAndAlwaysReturnsAWellFormedResult()
    {
        var rng = new Random(Seed + 1);
        var seen = new HashSet<string>();
        for (var i = 0; i < 3000; i++)
        {
            var text = RandomText(rng);
            var forecast = rng.Next(10) == 0 ? null : RandomForecast(rng);
            var result = ClaimDataCrossCheck.Evaluate(text, forecast, RandomCurrent(rng), Now);
            Assert.Contains(result.Status, ValidStatuses);
            seen.Add(result.Status);
            Assert.False(string.IsNullOrWhiteSpace(result.Summary));
            Assert.True(result.Evidence.Count is 0 or 4, $"Evidence count {result.Evidence.Count} for '{text}'");
            if (result.Status == ClaimDataCrossCheck.NoClaim) Assert.Empty(result.Evidence);
            if (result.Status is ClaimDataCrossCheck.Supported or ClaimDataCrossCheck.NotSupported)
                Assert.NotEmpty(result.Evidence);
        }
        Assert.Equal(ValidStatuses.Order().ToArray(), seen.Order().ToArray()); // bộ sinh phải chạm cả bốn trạng thái
    }

    [Fact]
    public void MoreRainNeverTurnsASupportedRainClaimIntoAnythingElse()
    {
        var rng = new Random(Seed + 2);
        for (var i = 0; i < 2000; i++)
        {
            var today = Math.Round(rng.NextDouble() * 80, 2);
            var delta = Math.Round(rng.NextDouble() * 50, 2);
            var current = Math.Round(rng.NextDouble() * 20, 2);
            WeatherForecast Make(double day) => new(1, "x", 16, 108, "s", "u", "o", "z", Now,
                Enumerable.Range(0, 48).Select(h => new HourlyWeatherForecast(DayStart.AddHours(h), 25, 80, 0, 50, 10, 0)).ToList(),
                [new DailyWeatherForecast(new DateOnly(2026, 12, 18), 22, 28, day, 40, 0)]);
            var low = ClaimDataCrossCheck.Evaluate("Mưa rất to", Make(today), new CurrentWeatherBuilder(current).Build(), Now).Status;
            var high = ClaimDataCrossCheck.Evaluate("Mưa rất to", Make(today + delta), new CurrentWeatherBuilder(current).Build(), Now).Status;
            if (low == ClaimDataCrossCheck.Supported) Assert.Equal(ClaimDataCrossCheck.Supported, high);
            if (high == ClaimDataCrossCheck.NotSupported) Assert.Equal(ClaimDataCrossCheck.NotSupported, low);
        }
    }

    private sealed record CurrentWeatherBuilder(double Mm)
    {
        public CurrentWeather Build() => new(1, "x", 16, 108, "s", "u", "o", "z", Now, Now, 900, 25, 27, 80, Mm, 10, 90, 0, true);
    }

    [Fact]
    public void FloodOnlyClaimsAreNeverContradicted()
    {
        var rng = new Random(Seed + 3);
        string[] floodOnly = ["Ngập sâu quá", "Nước lên nhanh", "Nước dâng cao", "Lũ lụt nặng", "ngap roi", "nuoc tran vao nha"];
        for (var i = 0; i < 2000; i++)
        {
            var text = floodOnly[rng.Next(floodOnly.Length)] + " " + (rng.Next(3) == 0 ? "ở bờ sông" : "");
            var status = ClaimDataCrossCheck.Evaluate(text, RandomForecast(rng), RandomCurrent(rng), Now).Status;
            Assert.NotEqual(ClaimDataCrossCheck.NotSupported, status);
        }
    }

    [Fact]
    public void PolicyNeverLowersALevelAndOnlyNotSupportedRaisesIt()
    {
        var rng = new Random(Seed + 4);
        string[] levels = ["LOW", "MEDIUM", "HIGH", "", "junk", "low", null!];
        string[] statuses = [.. ValidStatuses, "junk", "", null!];
        int Rank(string l) => l switch { "HIGH" => 2, "MEDIUM" => 1, _ => 0 };
        for (var i = 0; i < 2000; i++)
        {
            var rumor = levels[rng.Next(levels.Length)]; var status = statuses[rng.Next(statuses.Length)];
            var combined = VerificationPolicy.Combine(rumor, status);
            Assert.Contains(combined, new[] { "LOW", "MEDIUM", "HIGH" });
            Assert.True(Rank(combined) >= Rank(rumor ?? ""), $"{rumor}+{status} -> {combined}");
            if (status != ClaimDataCrossCheck.NotSupported) Assert.Equal(Rank(rumor ?? ""), Rank(combined));
            else Assert.True(Rank(combined) <= Rank(rumor ?? "") + 1);
        }
    }

    private sealed class FuzzHandler(Func<string> body, HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body(), Encoding.UTF8, "application/json") });
    }

    private static string RandomJson(Random rng, int depth = 0)
    {
        switch (rng.Next(depth > 3 ? 5 : 8))
        {
            case 0: return "null";
            case 1: return rng.Next(2) == 0 ? "true" : "false";
            case 2: return (rng.NextDouble() * 10 - 2).ToString(CultureInfo.InvariantCulture);
            case 3: return "\"" + new string(Enumerable.Range(0, rng.Next(0, 12)).Select(_ => (char)rng.Next('a', 'z')).ToArray()) + "\"";
            case 4: return rng.Next(5) == 0 ? "{" : "[]";
            case 5:
                return "[" + string.Join(",", Enumerable.Range(0, rng.Next(0, 4)).Select(_ => RandomJson(rng, depth + 1))) + "]";
            default:
                var keys = new[] { "suggestion", "scores", "reasons", "model_version", "verification", "level", "score", "signals", "style_score", "x" };
                return "{" + string.Join(",", Enumerable.Range(0, rng.Next(0, 6)).Select(_ =>
                    $"\"{keys[rng.Next(keys.Length)]}\":{RandomJson(rng, depth + 1)}")) + "}";
        }
    }

    [Fact]
    public async Task ClientNeverThrowsOnArbitraryResponsesAndOnlyReturnsWellFormedAssessments()
    {
        var rng = new Random(Seed + 5);
        string[] suggestions = ["LIKELY_OK", "REVIEW", "REVIEW_HIGH", "AUTO_DELETE", "", "review"];
        int returned = 0;
        for (var i = 0; i < 1500; i++)
        {
            string Body() => rng.Next(3) == 0 ? RandomJson(rng) :
                $$"""{"suggestion":"{{suggestions[rng.Next(suggestions.Length)]}}","scores":{{(rng.Next(4) == 0 ? "null" : "{\"toxic\":" + rng.NextDouble().ToString(CultureInfo.InvariantCulture) + "}")}},"reasons":{{(rng.Next(4) == 0 ? "5" : "[]")}},"verification":{{RandomJson(rng)}}}""";
            var status = rng.Next(6) == 0 ? HttpStatusCode.InternalServerError : HttpStatusCode.OK;
            var client = new ContentModerationClient(new HttpClient(new FuzzHandler(Body, status)) { BaseAddress = new Uri("http://ai.test/") },
                NullLogger<ContentModerationClient>.Instance);
            var result = await client.AssessAsync("bài viết", default);
            if (result is null) continue;
            returned++;
            Assert.Contains(result.Suggestion, new[] { "LIKELY_OK", "REVIEW", "REVIEW_HIGH" });
            Assert.NotNull(result.Scores); Assert.NotNull(result.Reasons); Assert.NotNull(result.ModelVersion);
            if (result.Verification is { } v) Assert.Contains(v.Level, new[] { "LOW", "MEDIUM", "HIGH" });
        }
        Assert.True(returned > 0, "Kiểm thử phải sinh ra ít nhất một phản hồi hợp lệ để không rỗng nghĩa.");
    }

    [Fact]
    public async Task ClientNeverBreaksOnRandomTextOfRandomLengthIncludingEmojiAtTheCut()
    {
        var rng = new Random(Seed + 6);
        var handler = new FuzzHandler(() => """{"suggestion":"LIKELY_OK","scores":{"toxic":0},"reasons":[],"model_version":"v"}""", HttpStatusCode.OK);
        var client = new ContentModerationClient(new HttpClient(handler) { BaseAddress = new Uri("http://ai.test/") },
            NullLogger<ContentModerationClient>.Instance);
        for (var i = 0; i < 400; i++)
        {
            var sb = new StringBuilder();
            var length = rng.Next(0, 3) == 0 ? rng.Next(9980, 10030) : rng.Next(0, 300);
            while (sb.Length < length) sb.Append(rng.Next(6) == 0 ? "😀" : ((char)rng.Next(0x20, 0x3000)).ToString());
            var result = await client.AssessAsync(sb.ToString(), default);
            if (string.IsNullOrWhiteSpace(sb.ToString())) Assert.Null(result); else Assert.NotNull(result);
        }
    }
}
